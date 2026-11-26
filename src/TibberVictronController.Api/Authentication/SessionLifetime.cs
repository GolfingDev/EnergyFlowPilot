using System.Globalization;
using Microsoft.AspNetCore.Authentication;

namespace TibberVictronController.Api.Authentication;

/// <summary>
/// How long a sign-in lasts. Until 2026-11-26 the session was a browser-session cookie with 12 hours of sliding
/// lifetime: it was lost whenever the browser or the installed app was closed (phones do that constantly) and after
/// every night without a request, so users had to sign in several times a day (8 sign-ins on 2026-11-25).
/// Now the cookie is persistent, lasts while the app is used at least once in <see cref="IdleTimeout"/>, and ends for
/// good <see cref="MaximumAge"/> after the sign-in, so roles removed in Entra stop working at the latest then.
/// </summary>
public static class SessionLifetime
{
    public static readonly TimeSpan IdleTimeout = TimeSpan.FromDays(30);
    public static readonly TimeSpan MaximumAge = TimeSpan.FromDays(90);

    private const string SignedInAtKey = "efp.signedInAtUtc";

    /// <summary>Remembers the moment of the real sign-in; sliding renewals keep it, unlike the ticket's issue time.</summary>
    public static void Stamp(AuthenticationProperties properties, DateTimeOffset nowUtc) =>
        properties.Items[SignedInAtKey] = nowUtc.ToString("O", CultureInfo.InvariantCulture);

    /// <summary>
    /// True when the sign-in is older than <see cref="MaximumAge"/>. A session without a readable stamp (issued before
    /// this rule existed) is not ended here; it runs out by its own, shorter lifetime.
    /// </summary>
    public static bool IsOver(AuthenticationProperties properties, DateTimeOffset nowUtc) =>
        properties.Items.TryGetValue(SignedInAtKey, out var stamp) &&
        DateTimeOffset.TryParse(stamp, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var signedInAt) &&
        nowUtc - signedInAt > MaximumAge;
}
