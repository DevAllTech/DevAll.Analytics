using System.Globalization;

namespace DevAll.Analytics;

/// <summary>Wire-format helpers shared by every component (kept identical to the Flutter SDK).</summary>
internal static class DevAllFormat
{
    /// <summary>
    /// ISO-8601 UTC with millisecond precision (e.g. <c>2025-01-01T12:00:00.000Z</c>),
    /// the same format the Flutter SDK produces with <c>toUtc().toIso8601String()</c>.
    /// </summary>
    public static string Iso(DateTime value) =>
        value.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);

    public static string Name(DevAllEventType type) => type.ToString().ToLowerInvariant();

    public static string Name(DevAllEnvironment environment) => environment.ToString().ToLowerInvariant();
}
