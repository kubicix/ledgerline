namespace Ledgerline.Web.Auth;

/// <summary>Keycloak claim names the UI relies on.</summary>
public static class AuthClaims
{
    /// <summary>The Keycloak session id. It keys the server-side token store.</summary>
    public const string SessionId = "sid";

    /// <summary>The displayed user name.</summary>
    public const string Name = "preferred_username";

    /// <summary>Realm roles, as the realm's <c>realm-roles</c> mapper names them (the services use the same claim).</summary>
    public const string Roles = "roles";
}
