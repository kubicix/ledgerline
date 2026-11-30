using System.Globalization;
using Ledgerline.Web.Api;

namespace Ledgerline.Web.Tests;

public class TimeFormatterTests
{
    [Fact]
    public void Time_is_shown_in_utc_to_the_second()
    {
        var local = DateTimeOffset.Parse("2026-11-13T13:15:30.987+03:00", CultureInfo.InvariantCulture);

        TimeFormatter.Format(local).ShouldBe("2026-11-13 10:15:30 UTC");
    }

    [Fact]
    public void Precise_time_adds_the_milliseconds()
    {
        var utc = DateTimeOffset.Parse("2026-11-13T10:15:30.4Z", CultureInfo.InvariantCulture);

        TimeFormatter.FormatPrecise(utc).ShouldBe("2026-11-13 10:15:30.400 UTC");
    }

    [Fact]
    public void The_current_culture_does_not_change_the_text()
    {
        var before = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("ar-SA");
            TimeFormatter.Format(DateTimeOffset.Parse("2026-11-13T10:15:30Z", CultureInfo.InvariantCulture)).ShouldBe("2026-11-13 10:15:30 UTC");
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }
}
