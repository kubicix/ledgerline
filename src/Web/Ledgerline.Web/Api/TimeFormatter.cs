using System.Globalization;

namespace Ledgerline.Web.Api;

/// <summary>Shows a point in time in UTC with the invariant culture. No local time zone conversion, so every viewer reads the same text.</summary>
public static class TimeFormatter
{
    /// <summary><c>2026-11-13 10:15:30 UTC</c>.</summary>
    public static string Format(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);

    /// <summary><c>2026-11-13 10:15:30.400 UTC</c>: for the timeline, where entries fall within the same second.</summary>
    public static string FormatPrecise(DateTimeOffset time) => time.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss.fff 'UTC'", CultureInfo.InvariantCulture);
}
