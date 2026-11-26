using System.Security.Authentication;
using System.Text.Json;
using MQTTnet;
using MQTTnet.Adapter;
using MQTTnet.Formatter;
using TibberVictronController.Business.Abstractions;
using TibberVictronController.Business.Energy;
using TibberVictronController.Business.Models;
using TibberVictronController.Dal.BmwCarData;

namespace TibberVictronController.Api.EvCharging;

/// <summary>
/// BMW CarData link (read-only): device-code sign-in, hourly token renewal and the MQTT stream that pushes the car's
/// state of charge. BMW allows one stream per account and the stream password (ID token) expires after an hour, so
/// the connection is renewed shortly before expiry. The last values are persisted because the stream does not
/// replay them after a restart.
/// </summary>
public sealed class CarDataService(
    IServiceScopeFactory scopes,
    CarStatusStore store,
    IUtcClock clock,
    ILogger<CarDataService> logger) : BackgroundService, IVehicleChargingHistorySource
{
    // BMW allows about 50 REST calls per day; a container lookup or creation costs one or two of them as well.
    private const int DailyPollLimit = 40;
    private static readonly TimeSpan PollWhenSilentFor = TimeSpan.FromHours(1);
    private static readonly TimeSpan MinimumPollGap = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan PollCheckInterval = TimeSpan.FromMinutes(1);
    private readonly SemaphoreSlim pollRequested = new(0);
    private readonly SemaphoreSlim pollGate = new(1, 1);
    private DateOnly pollDay;
    private int pollsToday;
    private DateTimeOffset? lastPollAtUtc;
    private bool wasPlugged;
    private string? accessToken;
    private string? pollVin;
    private const string StreamHost = "customer.streaming-cardata.bmwgroup.com";
    private const int StreamPort = 9000;
    private static readonly TimeSpan TokenRenewalMargin = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan IdleCheckInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan SnapshotPersistInterval = TimeSpan.FromMinutes(1);
    private static readonly TimeSpan MaximumBackoff = TimeSpan.FromMinutes(10);
    private readonly SemaphoreSlim wake = new(0);
    private readonly object signInGate = new();
    private CancellationTokenSource? signInCancellation;
    private CancellationToken stopping;
    private CancellationTokenSource? currentRound;
    private DateTimeOffset snapshotPersistedAtUtc = DateTimeOffset.MinValue;
    private bool firstMessageLogged;
    // Last logged raw value per descriptor (this process run only); also the lock for the diagnostic log.
    private readonly Dictionary<string, string> loggedValues = new(StringComparer.Ordinal);
    private (double? Soc, double? Odometer) lastSample;

    public async Task<CarDataConnectionState> StartSignInAsync(CancellationToken cancellationToken)
    {
        var settings = await ReadSettingsAsync(cancellationToken);
        if (settings.ClientId is null)
            throw new MissingSettingException("Zuerst die BMW CarData Client-ID in den Einstellungen eintragen.", ControllerSettingDefaults.BmwCarDataClientIdKey);
        CarDataDeviceFlow flow;
        await using (var scope = scopes.CreateAsyncScope())
            flow = await scope.ServiceProvider.GetRequiredService<CarDataAuthClient>().StartAsync(settings.ClientId, clock.UtcNow, cancellationToken);

        var state = new CarDataConnectionState(CarDataConnectionStatus.SignInPending,
            "Anmeldung auf der BMW-Seite bestaetigen.", flow.UserCode, flow.VerificationUrl, flow.ExpiresAtUtc);
        store.SetConnection(state);
        CancellationToken token;
        lock (signInGate)
        {
            signInCancellation?.Cancel();
            signInCancellation = CancellationTokenSource.CreateLinkedTokenSource(stopping);
            token = signInCancellation.Token;
        }

        _ = Task.Run(() => CompleteSignInAsync(settings.ClientId, flow, token), CancellationToken.None);
        return state;
    }

    public async Task SignOutAsync(CancellationToken cancellationToken)
    {
        lock (signInGate) signInCancellation?.Cancel();
        await SaveAsync(ControllerSettingDefaults.BmwCarDataRefreshTokenKey, null, ControllerSettingSensitivity.Sensitive, cancellationToken);
        await SaveAsync(ControllerSettingDefaults.BmwCarDataGcidKey, null, ControllerSettingSensitivity.Sensitive, cancellationToken);
        await SaveAsync(ControllerSettingDefaults.BmwCarDataSignInProblemKey, ControllerSettingDefaults.BmwCarDataNoSnapshot,
            ControllerSettingSensitivity.Normal, cancellationToken);
        store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.SignInRequired, "Von BMW abgemeldet."));
        InterruptRound();
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        stopping = stoppingToken;
        await RestoreSnapshotAsync(stoppingToken);
        var backoff = TimeSpan.FromSeconds(30);
        while (!stoppingToken.IsCancellationRequested)
        {
            using var round = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            Volatile.Write(ref currentRound, round);
            // Whether a sign-in or sign-out ended the round; read before the round is cancelled for cleanup.
            var interrupted = false;
            try
            {
                var settings = await ReadSettingsAsync(stoppingToken);
                if (settings.ClientId is null || settings.RefreshToken is null)
                {
                    // A running sign-in shows its own code; it must not be replaced by the idle state.
                    if (store.Connection.Status != CarDataConnectionStatus.SignInPending)
                        store.SetConnection(settings.ClientId is null
                            ? CarDataConnectionState.NotConfigured
                            : new CarDataConnectionState(CarDataConnectionStatus.SignInRequired, settings.SignInProblem ?? "Noch nicht bei BMW angemeldet."));
                    await WaitAsync(IdleCheckInterval, stoppingToken);
                    continue;
                }

                store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.Connecting, "Verbindung zu BMW CarData wird aufgebaut."));
                CarDataTokens tokens;
                await using (var scope = scopes.CreateAsyncScope())
                    tokens = await scope.ServiceProvider.GetRequiredService<CarDataAuthClient>()
                        .RefreshAsync(settings.ClientId, settings.RefreshToken, settings.Gcid, stoppingToken);
                await StoreTokensAsync(tokens, settings, stoppingToken);
                var gcid = tokens.Gcid ?? throw new InvalidOperationException("BMW liefert keine Kundenkennung (GCID).");
                Volatile.Write(ref accessToken, tokens.AccessToken);
                pollVin = settings.Vin;
                // Queries run beside the stream for the whole round; a silent stream is then bridged by them.
                var polling = PollLoopAsync(round.Token);
                try
                {
                    await StreamUntilRenewalAsync(gcid, tokens, settings.Vin, round.Token);
                }
                finally
                {
                    interrupted = round.IsCancellationRequested;
                    round.Cancel();
                    await polling;
                }
                backoff = TimeSpan.FromSeconds(30);
            }
            catch (CarDataSignInRequiredException exception)
            {
                logger.LogWarning("BMW CarData: {Reason}", exception.Message);
                try
                {
                    await SaveAsync(ControllerSettingDefaults.BmwCarDataRefreshTokenKey, null, ControllerSettingSensitivity.Sensitive, stoppingToken);
                    await SaveAsync(ControllerSettingDefaults.BmwCarDataSignInProblemKey, exception.Message, ControllerSettingSensitivity.Normal, stoppingToken);
                    store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.SignInRequired, exception.Message));
                }
                catch (Exception saveError) when (!stoppingToken.IsCancellationRequested)
                {
                    // The rejected token is still stored, so the next round would ask BMW again at once; wait first.
                    // An exception leaving ExecuteAsync here would make the host stop the whole process.
                    logger.LogWarning(saveError, "BMW CarData: Abmeldung konnte nicht gespeichert werden.");
                    backoff = await WaitAfterFailureAsync(backoff, stoppingToken);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (OperationCanceledException) when (interrupted)
            {
                // Sign-in or sign-out ended this round; the next round uses the new state right away.
            }
            catch (Exception exception)
            {
                // Also a cancellation that nobody asked for (HTTP timeout at BMW): retried with backoff like any other
                // failure instead of at once.
                var reason = exception is OperationCanceledException ? "Zeitüberschreitung bei BMW CarData." : exception.Message;
                logger.LogWarning("BMW CarData nicht verbunden: {Reason}", reason);
                store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.Error,
                    $"{reason} Neuer Versuch in {backoff.TotalMinutes:0.#} min."));
                backoff = await WaitAfterFailureAsync(backoff, stoppingToken);
            }
        }
    }

    /// <summary>Waits the backoff (ended early by a sign-in, a sign-out or shutdown) and returns the next, longer one.</summary>
    private async Task<TimeSpan> WaitAfterFailureAsync(TimeSpan backoff, CancellationToken stoppingToken)
    {
        // The loop condition ends the service on shutdown; no cancellation needs to leave ExecuteAsync for that.
        await WaitAsync(backoff, stoppingToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return TimeSpan.FromTicks(Math.Min(backoff.Ticks * 2, MaximumBackoff.Ticks));
    }

    private async Task StreamUntilRenewalAsync(string gcid, CarDataTokens tokens, string? vin, CancellationToken cancellationToken)
    {
        using var client = new MqttClientFactory().CreateMqttClient();
        var disconnected = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        client.ApplicationMessageReceivedAsync += eventArguments =>
            HandleMessageAsync(eventArguments.ApplicationMessage.ConvertPayloadToString(), vin, "Datenstrom");
        client.DisconnectedAsync += eventArguments =>
        {
            disconnected.TrySetResult(eventArguments.ReasonString ?? eventArguments.Reason.ToString());
            return Task.CompletedTask;
        };

        var options = new MqttClientOptionsBuilder()
            .WithTcpServer(StreamHost, StreamPort)
            .WithClientId(gcid)
            .WithCredentials(gcid, tokens.IdToken)
            .WithProtocolVersion(MqttProtocolVersion.V311)
            .WithCleanSession()
            .WithKeepAlivePeriod(TimeSpan.FromSeconds(30))
            .WithTlsOptions(tls => tls.UseTls().WithSslProtocols(SslProtocols.Tls13))
            .Build();
        try
        {
            await client.ConnectAsync(options, cancellationToken);
        }
        catch (MqttConnectingFailedException exception)
        {
            throw new InvalidOperationException(
                $"BMW-Datenstrom lehnt die Verbindung ab ({exception.Message}). CarData Streaming im BMW-Portal abonniert und konfiguriert?", exception);
        }

        var topic = $"{gcid}/{vin ?? "+"}";
        var subscription = await client.SubscribeAsync(new MqttClientSubscribeOptionsBuilder().WithTopicFilter(topic).Build(), cancellationToken);
        // A refused subscription would leave a connected but silent stream; make it visible and retry later.
        var granted = subscription.Items.FirstOrDefault()?.ResultCode.ToString() ?? "keine Antwort";
        store.UpdateStream(current => current with { Subscription = $"{(vin is null ? "alle Fahrzeuge" : "VIN " + vin)}: {granted}" });
        logger.LogInformation("BMW CarData: Abonnement {Scope} -> {Result}.", vin is null ? "alle Fahrzeuge" : "VIN", granted);
        if (!granted.StartsWith("Granted", StringComparison.Ordinal))
            throw new MissingSettingException($"BMW lehnt das Abonnement des Datenstroms ab ({granted}). VIN in den Einstellungen eintragen statt 'auto'.", ControllerSettingDefaults.BmwCarDataVinKey);
        firstMessageLogged = false;
        store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.Connected,
            "Mit BMW CarData verbunden. Werte kommen, sobald das Auto Daten sendet.", ConnectedSinceUtc: clock.UtcNow));
        logger.LogInformation("BMW CarData verbunden ({Vehicle}).", vin ?? "alle Fahrzeuge");

        var renewal = tokens.ExpiresIn > TokenRenewalMargin * 2 ? tokens.ExpiresIn - TokenRenewalMargin : tokens.ExpiresIn / 2;
        var finished = await Task.WhenAny(disconnected.Task, Task.Delay(renewal, cancellationToken));
        if (finished == disconnected.Task)
            throw new InvalidOperationException($"BMW-Datenstrom getrennt ({disconnected.Task.Result}).");
        cancellationToken.ThrowIfCancellationRequested();
        // Planned renewal: the next round fetches a fresh ID token and reconnects.
        await client.DisconnectAsync(new MqttClientDisconnectOptionsBuilder().Build(), CancellationToken.None);
    }

    private async Task HandleMessageAsync(string json, string? vin, string source)
    {
        var now = clock.UtcNow;
        LogRawValues(json, source);
        var (messageVin, descriptors, problem) = CarDataMessageParser.Describe(json);
        if (problem is null && vin is not null && messageVin is not null && !string.Equals(vin, messageVin, StringComparison.OrdinalIgnoreCase))
            problem = "Nachricht fuer ein anderes Fahrzeug.";
        store.UpdateStream(current => current with
        {
            MessagesReceived = current.MessagesReceived + 1,
            LastMessageAtUtc = now,
            LastDescriptors = descriptors,
            LastProblem = problem
        });
        if (!firstMessageLogged)
        {
            firstMessageLogged = true;
            logger.LogInformation("BMW CarData: erste Nachricht empfangen, Datenpunkte {Descriptors}{Problem}.",
                string.Join(", ", descriptors), problem is null ? string.Empty : " – " + problem);
        }

        var updated = false;
        var previousPlug = store.Car.PluggedRawValue;
        var snapshot = store.UpdateCar(current =>
        {
            var next = CarDataMessageParser.Apply(current, json, vin, now);
            updated = next is not null;
            return next ?? current;
        });
        if (snapshot.PluggedRawValue != previousPlug)
            logger.LogInformation("BMW CarData: Steckerstatus '{Raw}' -> {Plugged}.", snapshot.PluggedRawValue,
                snapshot.IsPlugged switch { true => "angesteckt", false => "nicht angesteckt", null => "nicht erkannt" });
        if (updated) await RecordSampleAsync(snapshot, now);
        if (!updated || now - snapshotPersistedAtUtc < SnapshotPersistInterval) return;
        snapshotPersistedAtUtc = now;
        try
        {
            await SaveAsync(ControllerSettingDefaults.BmwCarDataLastSnapshotKey, JsonSerializer.Serialize(snapshot),
                ControllerSettingSensitivity.Normal, stopping);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Letzte Fahrzeugwerte konnten nicht gespeichert werden.");
        }
    }

    // Shows what BMW really sends and when, so descriptors selected in the portal can be judged from the log. Only
    // changed values are logged: an awake car repeats its full state every few seconds (seen 2026-11-05).
    private void LogRawValues(string json, string source)
    {
        var lines = new List<string>();
        lock (loggedValues)
        {
            foreach (var raw in CarDataMessageParser.ReadValues(json))
            {
                var evaluated = CarDataMessageParser.IsEvaluated(raw.Descriptor);
                if (loggedValues.TryGetValue(raw.Descriptor, out var previous) && previous == raw.Value) continue;
                loggedValues[raw.Descriptor] = raw.Value;
                lines.Add($"{raw.Descriptor} = {raw.Value}{(raw.Unit is null ? string.Empty : " " + raw.Unit)} " +
                    $"({raw.Timestamp ?? "ohne Zeitstempel"}){(evaluated ? string.Empty : " [nicht ausgewertet]")}");
            }
        }

        if (lines.Count > 0) logger.LogInformation("BMW CarData Rohwerte ({Source}): {Values}", source, string.Join("; ", lines));
    }

    /// <summary>"Jetzt abfragen" on the car page; still subject to the daily limit.</summary>
    public void RequestPoll() => pollRequested.Release();

    private async Task PollLoopAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                var manual = await pollRequested.WaitAsync(PollCheckInterval, token);
                var trigger = manual ? "von Hand" : DueTrigger();
                if (trigger is not null) await PollAsync(trigger, manual, token);
            }
        }
        catch (OperationCanceledException)
        {
            // Round ended.
        }
    }

    // Plugging in at the wallbox is when the planner most needs a fresh state of charge.
    private string? DueTrigger()
    {
        var now = clock.UtcNow;
        using var scope = scopes.CreateScope();
        var plugged = scope.ServiceProvider.GetService<IEvChargerStatusSource>()?.Current.IsVehiclePlugged ?? false;
        var justPlugged = plugged && !wasPlugged;
        wasPlugged = plugged;
        if (lastPollAtUtc is { } last && now - last < MinimumPollGap) return null;
        if (justPlugged) return "Auto angesteckt";
        var lastData = store.Car.LastMessageAtUtc;
        var silent = lastData is null || now - lastData > PollWhenSilentFor;
        return silent && (lastPollAtUtc is null || now - lastPollAtUtc >= PollWhenSilentFor) ? "Datenstrom still" : null;
    }

    /// <summary>
    /// The car's charging history for the one-time import into the cost split. Uses the controller's own sign-in (a
    /// second client would renew the BMW tokens and end this sign-in) and counts every page against the daily limit.
    /// </summary>
    public async Task<IReadOnlyList<VehicleChargingSession>> GetSessionsAsync(DateTimeOffset fromUtc, DateTimeOffset toUtc,
        CancellationToken cancellationToken = default)
    {
        // BMW rejected one request over the whole year with HTTP 400 (2026-11-26) and a time in the future is not
        // sensible either: windows of 30 days up to now, newest first, as the community integrations do.
        const int MaximumCalls = 24;
        var window = TimeSpan.FromDays(30);
        await pollGate.WaitAsync(cancellationToken);
        try
        {
            var now = clock.UtcNow;
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            if (today != pollDay) (pollDay, pollsToday) = (today, 0);
            if (Volatile.Read(ref accessToken) is not { } token1)
                throw new InvalidOperationException("BMW liefert kein Zugriffstoken für Abfragen; bitte auf der Seite Auto neu anmelden.");
            await using var scope = scopes.CreateAsyncScope();
            var api = scope.ServiceProvider.GetRequiredService<CarDataApiClient>();
            var sessions = new List<VehicleChargingSession>();
            var vin = pollVin ?? store.Car.Vin;
            var calls = 0;
            async Task<T> CallAsync<T>(Func<Task<T>> call)
            {
                if (calls >= MaximumCalls || pollsToday >= DailyPollLimit)
                    throw new InvalidOperationException($"Tageslimit von {DailyPollLimit} BMW-Abfragen erreicht; bitte morgen erneut versuchen.");
                calls++;
                pollsToday++;
                return await call();
            }

            vin ??= await CallAsync(() => api.GetPrimaryVinAsync(token1, cancellationToken))
                ?? throw new InvalidOperationException("BMW nennt kein Fahrzeug, für das dieses Konto Hauptnutzer ist.");
            var end = toUtc < now ? toUtc : now;
            for (var windowEnd = end; windowEnd > fromUtc; windowEnd -= window)
            {
                var windowStart = windowEnd - window > fromUtc ? windowEnd - window : fromUtc;
                string? next = null;
                try
                {
                    do
                    {
                        var page = next;
                        var (found, nextToken) = await CallAsync(() => api.GetChargingHistoryAsync(token1, vin, windowStart, windowEnd, page, cancellationToken));
                        sessions.AddRange(found);
                        next = nextToken == page ? null : nextToken;
                    } while (next is not null);
                }
                catch (InvalidOperationException exception) when (sessions.Count > 0 || windowEnd < end)
                {
                    // Older windows may be beyond what BMW keeps: keep what the newer ones returned.
                    logger.LogWarning("BMW CarData: Ladehistorie vor {WindowEnd:yyyy-MM-dd} nicht abrufbar: {Reason}", windowEnd, exception.Message);
                    break;
                }
            }

            logger.LogInformation("BMW CarData: Ladehistorie abgefragt, {Count} Ladevorgänge mit {Calls} Abfragen.", sessions.Count, calls);
            return sessions;
        }
        catch (CarDataQuotaExceededException exception)
        {
            pollsToday = DailyPollLimit;
            throw new InvalidOperationException(exception.Message, exception);
        }
        finally
        {
            pollGate.Release();
        }
    }

    private async Task PollAsync(string trigger, bool manual, CancellationToken token)
    {
        await pollGate.WaitAsync(token);
        try
        {
            var now = clock.UtcNow;
            var today = DateOnly.FromDateTime(now.UtcDateTime);
            if (today != pollDay) (pollDay, pollsToday) = (today, 0);
            if (pollsToday >= DailyPollLimit)
            {
                SetPoll($"Tageslimit von {DailyPollLimit} Abfragen erreicht; nächste Abfrage morgen.", trigger);
                return;
            }

            if (Volatile.Read(ref accessToken) is not { } token1)
            {
                SetPoll("BMW liefert kein Zugriffstoken für Abfragen; bitte neu anmelden.", trigger);
                return;
            }

            pollsToday++;
            lastPollAtUtc = now;
            await using var scope = scopes.CreateAsyncScope();
            var api = scope.ServiceProvider.GetRequiredService<CarDataApiClient>();
            var vin = pollVin ?? store.Car.Vin ?? await api.GetPrimaryVinAsync(token1, token)
                ?? throw new InvalidOperationException("BMW nennt kein Fahrzeug, für das dieses Konto Hauptnutzer ist.");
            var containerId = await ContainerIdAsync(api, token1, token);
            var json = await api.GetTelematicDataAsync(token1, vin, containerId, token);
            await HandleMessageAsync(json, pollVin, "Abfrage");
            SetPoll(null, trigger);
            logger.LogInformation("BMW CarData: Abfrage ({Trigger}) erfolgreich.", trigger);
        }
        catch (CarDataQuotaExceededException exception)
        {
            pollsToday = DailyPollLimit;
            SetPoll(exception.Message, trigger);
        }
        catch (Exception exception) when (exception is InvalidOperationException or HttpRequestException or JsonException)
        {
            logger.LogWarning("BMW CarData: Abfrage fehlgeschlagen: {Reason}", exception.Message);
            SetPoll(exception.Message, trigger);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            // HTTP timeout, not the end of the round: without this the poll loop would end silently until the next
            // token renewal.
            logger.LogWarning("BMW CarData: Abfrage fehlgeschlagen: Zeitüberschreitung.");
            SetPoll("Zeitüberschreitung bei der Abfrage.", trigger);
        }
        finally
        {
            pollGate.Release();
        }
    }

    // The container is created once and remembered as "name|id"; a new container name (changed descriptor list)
    // invalidates the remembered id, so the fitting container is looked up or created on the next query.
    private async Task<string> ContainerIdAsync(CarDataApiClient api, string token1, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IControllerSettingStore>();
        var stored = (await settings.GetSettingAsync(ControllerSettingDefaults.BmwCarDataContainerIdKey, token))?.Value;
        var prefix = CarDataApiClient.ContainerName + "|";
        if (stored is not null && stored.StartsWith(prefix, StringComparison.Ordinal) && stored.Length > prefix.Length)
            return stored[prefix.Length..];
        var id = await api.EnsureContainerAsync(token1, CarDataMessageParser.RequiredDescriptors, token);
        await SaveAsync(ControllerSettingDefaults.BmwCarDataContainerIdKey, prefix + id, ControllerSettingSensitivity.Normal, token);
        return id;
    }

    private void SetPoll(string? problem, string trigger) =>
        store.SetPoll(new CarPollDiagnostics(lastPollAtUtc, pollsToday, DailyPollLimit, problem, trigger));

    // Each change of state of charge or odometer is kept: the consumption per km is learned from the drives.
    private async Task RecordSampleAsync(CarSnapshot snapshot, DateTimeOffset now)
    {
        var sample = (snapshot.StateOfChargePercent, snapshot.OdometerKm);
        if (sample.StateOfChargePercent is null && sample.OdometerKm is null || sample == lastSample) return;
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<ICarSampleRepository>()
                .AddAsync(new CarSample(now, snapshot.StateOfChargePercent, snapshot.OdometerKm), stopping);
            lastSample = sample;
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Fahrzeug-Messpunkt konnte nicht gespeichert werden.");
        }
    }

    private async Task CompleteSignInAsync(string clientId, CarDataDeviceFlow flow, CancellationToken cancellationToken)
    {
        var interval = flow.PollInterval;
        try
        {
            while (clock.UtcNow < flow.ExpiresAtUtc)
            {
                await Task.Delay(interval, cancellationToken);
                CarDataPollResult result;
                await using (var scope = scopes.CreateAsyncScope())
                    result = await scope.ServiceProvider.GetRequiredService<CarDataAuthClient>().PollAsync(clientId, flow, cancellationToken);
                switch (result.Outcome)
                {
                    case CarDataPollOutcome.Pending:
                        continue;
                    case CarDataPollOutcome.SlowDown:
                        interval += TimeSpan.FromSeconds(5);
                        continue;
                    case CarDataPollOutcome.Completed:
                        await StoreTokensAsync(result.Tokens!, null, cancellationToken);
                        await SaveAsync(ControllerSettingDefaults.BmwCarDataSignInProblemKey, ControllerSettingDefaults.BmwCarDataNoSnapshot,
                            ControllerSettingSensitivity.Normal, cancellationToken);
                        store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.Connecting, "Bei BMW angemeldet. Verbindung wird aufgebaut."));
                        logger.LogInformation("BMW CarData: Anmeldung abgeschlossen.");
                        InterruptRound();
                        return;
                    default:
                        store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.SignInRequired, result.Error));
                        return;
                }
            }

            store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.SignInRequired, "Der Anmeldecode ist abgelaufen. Bitte erneut anmelden."));
        }
        catch (OperationCanceledException)
        {
            // Replaced by a newer sign-in, a sign-out or shutdown.
        }
        catch (Exception exception)
        {
            logger.LogWarning("BMW-Anmeldung fehlgeschlagen: {Reason}", exception.Message);
            store.SetConnection(new CarDataConnectionState(CarDataConnectionStatus.SignInRequired, "BMW-Anmeldung fehlgeschlagen: " + exception.Message));
        }
    }

    private async Task StoreTokensAsync(CarDataTokens tokens, CarDataSettings? previous, CancellationToken cancellationToken)
    {
        // Only the refresh token and the account id are kept; the one-hour ID token lives in memory only.
        if (previous?.RefreshToken != tokens.RefreshToken)
            await SaveAsync(ControllerSettingDefaults.BmwCarDataRefreshTokenKey, tokens.RefreshToken, ControllerSettingSensitivity.Sensitive, cancellationToken);
        if (tokens.Gcid is not null && previous?.Gcid != tokens.Gcid)
            await SaveAsync(ControllerSettingDefaults.BmwCarDataGcidKey, tokens.Gcid, ControllerSettingSensitivity.Sensitive, cancellationToken);
    }

    private async Task RestoreSnapshotAsync(CancellationToken cancellationToken)
    {
        try
        {
            await using var scope = scopes.CreateAsyncScope();
            var value = (await scope.ServiceProvider.GetRequiredService<IControllerSettingStore>()
                .GetSettingAsync(ControllerSettingDefaults.BmwCarDataLastSnapshotKey, cancellationToken))?.Value;
            if (value is null || value == ControllerSettingDefaults.BmwCarDataNoSnapshot) return;
            if (JsonSerializer.Deserialize<CarSnapshot>(value) is { } snapshot) store.UpdateCar(_ => snapshot);
        }
        catch (Exception exception) when (exception is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // Runs before the service loop: anything escaping here (also a database error) would end ExecuteAsync and
            // make the host stop the whole process. The stream delivers fresh values anyway.
            logger.LogWarning("Gespeicherte Fahrzeugwerte sind unlesbar und werden ignoriert: {Reason}", exception.Message);
        }
    }

    private async Task<CarDataSettings> ReadSettingsAsync(CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        var settings = scope.ServiceProvider.GetRequiredService<IControllerSettingStore>();
        async Task<string?> Read(string key) => (await settings.GetSettingAsync(key, cancellationToken))?.Value;
        var clientId = await Read(ControllerSettingDefaults.BmwCarDataClientIdKey);
        var vin = await Read(ControllerSettingDefaults.BmwCarDataVinKey);
        var signInProblem = await Read(ControllerSettingDefaults.BmwCarDataSignInProblemKey);
        return new CarDataSettings(
            string.IsNullOrWhiteSpace(clientId) || clientId == ControllerSettingDefaults.BmwCarDataNotConfigured ? null : clientId,
            string.IsNullOrWhiteSpace(vin) || vin == ControllerSettingDefaults.BmwCarDataAutoVin ? null : vin.ToUpperInvariant(),
            await Read(ControllerSettingDefaults.BmwCarDataRefreshTokenKey),
            await Read(ControllerSettingDefaults.BmwCarDataGcidKey),
            string.IsNullOrWhiteSpace(signInProblem) || signInProblem == ControllerSettingDefaults.BmwCarDataNoSnapshot ? null : signInProblem);
    }

    private async Task SaveAsync(string key, string? value, ControllerSettingSensitivity sensitivity, CancellationToken cancellationToken)
    {
        await using var scope = scopes.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IControllerSettingStore>()
            .SaveSettingAsync(new ControllerSetting(key, value, sensitivity, clock.UtcNow), cancellationToken);
    }

    private void InterruptRound()
    {
        try
        {
            Volatile.Read(ref currentRound)?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The round has just ended on its own.
        }

        wake.Release();
    }

    private async Task WaitAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        // A sign-in or sign-out wakes the loop immediately instead of after the full delay.
        await wake.WaitAsync(delay, cancellationToken);
    }

    private sealed record CarDataSettings(string? ClientId, string? Vin, string? RefreshToken, string? Gcid, string? SignInProblem);
}
