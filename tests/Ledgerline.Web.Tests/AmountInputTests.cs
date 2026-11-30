using Bunit;
using Ledgerline.Web.Api;
using Ledgerline.Web.Components.Shared;

namespace Ledgerline.Web.Tests;

public class AmountInputTests
{
    // The seven binding cases of the plan come first; null means the text is invalid.
    [Theory]
    [InlineData("1", 100L)]
    [InlineData("1.5", 150L)]
    [InlineData("1.50", 150L)]
    [InlineData("0.01", 1L)]
    [InlineData("1.005", null)]
    [InlineData("-1", null)]
    [InlineData("abc", null)]
    [InlineData("0", 0L)]
    [InlineData("0.00", 0L)]
    [InlineData("12.34", 1234L)]
    [InlineData("007.5", 750L)]
    [InlineData("  12.50  ", 1250L)]
    [InlineData("92233720368547758.07", long.MaxValue)]
    public void AmountInput_parses_major_units_to_minor(string text, long? expectedMinor)
    {
        var parsed = AmountParser.TryParse(text, out var minor);

        parsed.ShouldBe(expectedMinor is not null);
        if (expectedMinor is not null) minor.ShouldBe(expectedMinor.Value);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1,50")]
    [InlineData("1,000.50")]
    [InlineData("+1")]
    [InlineData("-0")]
    [InlineData(".5")]
    [InlineData("1.")]
    [InlineData(".")]
    [InlineData("1.2.3")]
    [InlineData("1..5")]
    [InlineData("1 5")]
    [InlineData("1e2")]
    [InlineData("0x10")]
    [InlineData("1_000")]
    [InlineData("12.345")]
    [InlineData("1.5 TRY")]
    [InlineData("٣")]
    [InlineData("1.٥")]
    [InlineData("92233720368547758.08")]
    [InlineData("99999999999999999999")]
    public void AmountInput_rejects_text_that_is_not_an_amount(string? text)
    {
        AmountParser.TryParse(text, out var minor).ShouldBeFalse();

        minor.ShouldBe(0);
    }

    [Fact]
    public void Typing_a_valid_amount_reports_minor_units()
    {
        long? reported = -1;
        using var context = new BunitContext();
        var input = context.Render<AmountInput>(parameters => parameters
            .Add(component => component.ValueChanged, (long? value) => reported = value));

        input.Find("input").Change("12.50");

        reported.ShouldBe(1250);
        input.Find("input").ClassList.ShouldNotContain("invalid");
    }

    [Fact]
    public void Typing_text_that_is_not_an_amount_reports_nothing_and_marks_the_input()
    {
        long? reported = -1;
        using var context = new BunitContext();
        var input = context.Render<AmountInput>(parameters => parameters
            .Add(component => component.ValueChanged, (long? value) => reported = value));

        input.Find("input").Change("1.005");

        reported.ShouldBeNull();
        input.Find("input").ClassList.ShouldContain("invalid");
        input.Find("input").GetAttribute("aria-invalid").ShouldBe("true");
    }

    [Fact]
    public void Clearing_the_text_reports_nothing_without_marking_the_input()
    {
        long? reported = -1;
        using var context = new BunitContext();
        var input = context.Render<AmountInput>(parameters => parameters
            .Add(component => component.ValueChanged, (long? value) => reported = value));
        input.Find("input").Change("5");

        input.Find("input").Change("");

        reported.ShouldBeNull();
        input.Find("input").ClassList.ShouldNotContain("invalid");
    }

    [Theory]
    [InlineData(123450L, "1234.50")]
    [InlineData(5L, "0.05")]
    [InlineData(0L, "0.00")]
    public void A_value_given_to_the_input_is_shown_as_major_units_and_can_be_edited(long minor, string text)
    {
        long? reported = -1;
        using var context = new BunitContext();
        var input = context.Render<AmountInput>(parameters => parameters
            .Add(component => component.Value, minor)
            .Add(component => component.ValueChanged, (long? value) => reported = value));

        input.Find("input").GetAttribute("value").ShouldBe(text);
        AmountParser.TryParse(text, out var parsed).ShouldBeTrue();
        parsed.ShouldBe(minor);
        input.Find("input").Change("7");
        reported.ShouldBe(700);
    }

    [Fact]
    public void Without_a_value_the_input_starts_empty()
    {
        using var context = new BunitContext();

        var input = context.Render<AmountInput>();

        (input.Find("input").GetAttribute("value") ?? "").ShouldBeEmpty();
    }
}
