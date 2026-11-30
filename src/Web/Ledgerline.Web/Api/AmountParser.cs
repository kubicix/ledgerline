namespace Ledgerline.Web.Api;

/// <summary>
/// Turns the text a user typed in major units (<c>12.50</c>) into minor units (<c>1250</c>) with integer arithmetic only.
/// Every supported currency (TRY, EUR, USD) has two minor digits. One format only: ASCII digits with an optional
/// <c>.</c> and one or two digits after it. A comma is not accepted (it could be read as a thousands separator), nor
/// is a sign, an exponent, a prefix or a digit of another script. The parser does not judge the amount (zero or very
/// large); the API does.
/// </summary>
public static class AmountParser
{
    private const int MinorDigits = 2;
    private const long MinorPerMajor = 100;

    /// <summary>Parses <paramref name="text"/> (leading and trailing white space is ignored). <paramref name="minor"/> is 0 when the text is invalid.</summary>
    public static bool TryParse(string? text, out long minor)
    {
        minor = 0;
        var span = text.AsSpan().Trim();
        if (span.IsEmpty) return false;

        var separator = span.IndexOf('.');
        var whole = separator < 0 ? span : span[..separator];
        var fraction = separator < 0 ? default : span[(separator + 1)..];
        if (whole.IsEmpty || separator >= 0 && (fraction.IsEmpty || fraction.Length > MinorDigits)) return false;
        if (!TryParseDigits(whole, out var units) || !TryParseDigits(fraction, out var cents)) return false;
        for (var missing = fraction.Length; missing < MinorDigits; missing++) cents *= 10;

        if (units > (long.MaxValue - cents) / MinorPerMajor) return false;
        minor = units * MinorPerMajor + cents;
        return true;
    }

    /// <summary>ASCII digits only (<c>char.IsDigit</c> would accept other scripts). An empty span is 0 and is allowed: the caller checks the shape.</summary>
    private static bool TryParseDigits(ReadOnlySpan<char> digits, out long value)
    {
        value = 0;
        foreach (var character in digits)
        {
            if (character is < '0' or > '9') return false;
            var digit = character - '0';
            if (value > (long.MaxValue - digit) / 10) return false;
            value = value * 10 + digit;
        }

        return true;
    }
}
