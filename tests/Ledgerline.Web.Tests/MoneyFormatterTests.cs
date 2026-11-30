using Ledgerline.Web.Api;

namespace Ledgerline.Web.Tests;

public class MoneyFormatterTests
{
    [Theory]
    [InlineData(0L, "TRY", "0.00 TRY")]
    [InlineData(1L, "TRY", "0.01 TRY")]
    [InlineData(5L, "EUR", "0.05 EUR")]
    [InlineData(100L, "USD", "1.00 USD")]
    [InlineData(12345L, "TRY", "123.45 TRY")]
    [InlineData(-5L, "TRY", "-0.05 TRY")]
    [InlineData(-12345L, "TRY", "-123.45 TRY")]
    [InlineData(-100L, "EUR", "-1.00 EUR")]
    [InlineData(123456789012L, "USD", "1234567890.12 USD")]
    [InlineData(long.MaxValue, "TRY", "92233720368547758.07 TRY")]
    [InlineData(long.MinValue, "TRY", "-92233720368547758.08 TRY")]
    public void Minor_units_are_shown_in_major_units_with_the_currency_code(long minor, string currency, string expected) =>
        MoneyFormatter.Format(minor, currency).ShouldBe(expected);

    [Theory]
    [InlineData(0L, "0.00")]
    [InlineData(5L, "0.05")]
    [InlineData(123450L, "1234.50")]
    [InlineData(-5L, "-0.05")]
    [InlineData(long.MinValue, "-92233720368547758.08")]
    public void Minor_units_can_be_shown_in_major_units_without_a_currency(long minor, string expected) =>
        MoneyFormatter.FormatMajor(minor).ShouldBe(expected);

    [Fact]
    public void Formatting_does_not_depend_on_the_current_culture()
    {
        var previous = System.Globalization.CultureInfo.CurrentCulture;
        try
        {
            System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("tr-TR");

            MoneyFormatter.Format(123456789, "TRY").ShouldBe("1234567.89 TRY");
        }
        finally
        {
            System.Globalization.CultureInfo.CurrentCulture = previous;
        }
    }
}
