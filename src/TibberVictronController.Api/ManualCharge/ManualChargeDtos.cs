namespace TibberVictronController.Api.ManualCharge;

public sealed record ManualChargeRequestDto(
    int DurationMinutes,
    decimal PowerKw);

public sealed record ManualChargeStatusDto(
    bool IsActive,
    int PowerWatts,
    decimal PowerKw,
    DateTimeOffset? ExpiresAtUtc,
    int RemainingSeconds)
{
    /// <summary>Why a manual grid charge cannot be started right now (fixed tariff), shown next to the start button.</summary>
    public string? BlockedReason { get; init; }
}

public sealed record ManualChargeErrorDto(string Message);
