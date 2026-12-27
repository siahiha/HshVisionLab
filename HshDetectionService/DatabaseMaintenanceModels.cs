using System.Globalization;

namespace HshDetectionService;

public sealed class DatabaseMaintenanceSettings
{
    public bool Enabled { get; set; }
    public int IntervalDays { get; set; } = 1;
    public string LocalTime { get; set; } = "03:00";
    public int MinimumFreeMb { get; set; } = 64;
    public int MinimumFreePercent { get; set; } = 20;
    public bool Events { get; set; } = true;
    public bool Identity { get; set; } = true;

    public void Normalize()
    {
        IntervalDays = Math.Clamp(IntervalDays, 1, 30);
        MinimumFreeMb = Math.Clamp(MinimumFreeMb, 1, 102400);
        MinimumFreePercent = Math.Clamp(MinimumFreePercent, 1, 90);
        if (!TimeOnly.TryParseExact(LocalTime, "HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            LocalTime = "03:00";
    }

    // Calendar arithmetic keeps the selected wall-clock time across DST changes.
    public DateTimeOffset? NextRun(DateTimeOffset now, DateTimeOffset? lastAttempt, TimeZoneInfo zone)
    {
        if (!Enabled || (!Events && !Identity)) return null;
        var time = TimeOnly.ParseExact(LocalTime, "HH:mm", CultureInfo.InvariantCulture);
        DateTime today = TimeZoneInfo.ConvertTime(now, zone).Date;
        DateTime date = lastAttempt.HasValue
            ? TimeZoneInfo.ConvertTime(lastAttempt.Value, zone).Date.AddDays(IntervalDays) : today;
        DateTime local = DateTime.SpecifyKind(date.Add(time.ToTimeSpan()), DateTimeKind.Unspecified);
        // Skip a nonexistent local minute at a daylight-saving transition.
        while (zone.IsInvalidTime(local)) local = local.AddMinutes(1);
        return new DateTimeOffset(local, zone.GetUtcOffset(local)).ToUniversalTime();
    }
}

public sealed record DatabaseFileStatus(
    string Id,
    string FileName,
    string State = "Pending",
    long SizeBytes = 0,
    long WalBytes = 0,
    long FreeBytes = 0,
    long LogicalBytes = 0,
    int AutoVacuum = 0,
    long? BeforeBytes = null,
    long ReclaimedBytes = 0,
    string? Error = null);

public sealed record DatabaseMaintenanceStatus(
    string State,
    DateTimeOffset? StartedAtUtc,
    DateTimeOffset? FinishedAtUtc,
    DateTimeOffset? NextRunAtUtc,
    string? CurrentDatabase,
    IReadOnlyList<DatabaseFileStatus> Databases,
    string? Error = null)
{
    public bool IsRunning => State is "Running" or "Cancelling";
}
