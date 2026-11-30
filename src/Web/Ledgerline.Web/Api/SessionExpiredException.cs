namespace Ledgerline.Web.Api;

/// <summary>
/// The user has no usable session: no session id, no access token (ended session or failed refresh), or the gateway
/// rejected the token with 401. Nothing was sent, or what was sent was refused. A page sends the browser to the login
/// endpoint. The message never carries a token.
/// </summary>
public sealed class SessionExpiredException() : Exception("The session has ended. Log in again.");
