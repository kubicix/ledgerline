namespace Ledgerline.Web.Api;

/// <summary>
/// The user has no usable session: no session id, or no access token (ended session or failed refresh). Nothing was
/// sent. A page shows it as a problem with a login link and does not navigate. A 401 from the gateway is not this
/// exception: it is an <see cref="ApiProblemException"/> that the page shows with the same link, so a rejected token
/// cannot loop. The message never carries a token.
/// </summary>
public sealed class SessionExpiredException() : Exception("The session has ended. Log in again.");
