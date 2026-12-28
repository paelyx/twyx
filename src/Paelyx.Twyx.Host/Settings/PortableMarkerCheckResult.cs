namespace Paelyx.Twyx.Host.Settings;

internal readonly record struct PortableMarkerCheckResult(
    PortableMarkerStatus Status,
    string? Error = null);
