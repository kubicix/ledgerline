using System.Globalization;

namespace Ledgerline.Web.Api;

/// <summary>Shows minor units in major units with the currency code. No floating point; every supported currency has two minor digits.</summary>
public static class MoneyFormatter
{
    /// <summary><c>12345</c> and <c>TRY</c> give <c>123.45 TRY</c>; a negative amount keeps one leading minus.</summary>
    public static string Format(long minor, string currency) => FormatMajor(minor) + " " + currency;

    /// <summary>The same without the currency (<c>123.45</c>): the text an amount input shows and reads back.</summary>
    public static string FormatMajor(long minor)
    {
        // Work on the magnitude as ulong so long.MinValue and amounts below one major unit (-5 is -0.05) keep their sign.
        var magnitude = minor < 0 ? unchecked((ulong)(-(minor + 1))) + 1 : (ulong)minor;
        var sign = minor < 0 ? "-" : "";
        return string.Create(CultureInfo.InvariantCulture, $"{sign}{magnitude / 100}.{magnitude % 100:D2}");
    }
}
