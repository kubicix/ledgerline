using System.Globalization;

namespace Ledgerline.Web.Auth;

/// <summary>The tokens of one signed-in session.</summary>
public sealed record UserTokens(string AccessToken, string? RefreshToken, DateTimeOffset ExpiresAt)
{
    /// <summary>Keeps the tokens out of logs and debugger output; the record default would print them.</summary>
    public override string ToString() => "UserTokens { ExpiresAt = " + ExpiresAt.ToString("O", CultureInfo.InvariantCulture) + " }";
}
