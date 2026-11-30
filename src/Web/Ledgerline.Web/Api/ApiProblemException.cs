using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Ledgerline.Web.Api;

/// <summary>
/// An error answer from the gateway, mapped from <c>application/problem+json</c> (RFC 9457). A page shows
/// <see cref="Title"/>, <see cref="Detail"/> and <see cref="Errors"/>; never the raw body. Answers that are not
/// problem details (a plain 502, HTML) and a gateway that cannot be reached become generic problems.
/// </summary>
public sealed class ApiProblemException : Exception
{
    private const string TypePrefix = "urn:ledgerline:problem:";

    private static readonly JsonSerializerOptions ProblemJson = new(JsonSerializerDefaults.Web);

    public ApiProblemException(int status, string? type, string title, string? detail, IReadOnlyDictionary<string, string[]>? errors)
        : base(string.IsNullOrEmpty(detail) ? title : title + ": " + detail)
    {
        Status = status;
        Type = type;
        Title = title;
        Detail = detail;
        Errors = errors ?? new Dictionary<string, string[]>();
    }

    /// <summary>The HTTP status, or 0 when the gateway could not be reached.</summary>
    public int Status { get; }

    /// <summary>The problem type, for example <c>urn:ledgerline:problem:invalid-state</c>; <c>null</c> for a generic problem.</summary>
    public string? Type { get; }

    /// <summary>The problem code: the part of <see cref="Type"/> after <c>urn:ledgerline:problem:</c>.</summary>
    public string? Code => Type is not null && Type.StartsWith(TypePrefix, StringComparison.Ordinal) ? Type[TypePrefix.Length..] : null;

    public string Title { get; }

    public string? Detail { get; }

    /// <summary>Field errors of a <c>validation-failed</c> problem: field name to messages. Empty otherwise.</summary>
    public IReadOnlyDictionary<string, string[]> Errors { get; }

    /// <summary>
    /// True when the same request may succeed later: the gateway was unreachable, it answered 408, 429 or 5xx, or the
    /// service answered <c>request-in-progress</c>. A retry then keeps its Idempotency-Key (<see cref="IdempotentAction"/>).
    /// </summary>
    public bool IsRetryable => Status is 0 or 408 or 429 or >= 500 || Code == "request-in-progress";

    internal static ApiProblemException Unreachable() => new(0, null, "The server could not be reached", "Try again in a moment.", null);

    internal static ApiProblemException Generic(int status) => status switch
    {
        // A 401 is shown, not followed: the page offers a login link instead of redirecting, so a gateway that rejects
        // every token cannot send the browser round a loop with the identity provider.
        (int)HttpStatusCode.Unauthorized => new ApiProblemException(status, null, "The API did not accept your session", "Log in again to continue.", null),
        (int)HttpStatusCode.Forbidden => new ApiProblemException(status, null, "Forbidden", "Your account is not allowed to do this.", null),
        _ => new ApiProblemException(status, null, "Request failed", $"The server answered with HTTP {status}.", null)
    };

    /// <summary>Reads an error answer. Only <c>application/problem+json</c> is parsed; anything else, or a body that does not parse, gives a generic problem.</summary>
    internal static async Task<ApiProblemException> FromResponseAsync(HttpResponseMessage response, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        if (response.Content.Headers.ContentType?.MediaType != "application/problem+json") return Generic(status);
        try
        {
            var body = await response.Content.ReadFromJsonAsync<ProblemBody>(ProblemJson, ct);
            if (string.IsNullOrWhiteSpace(body?.Title)) return Generic(status);
            return new ApiProblemException(status, body.Type, body.Title, body.Detail, body.Errors);
        }
        catch (JsonException)
        {
            return Generic(status);
        }
    }

    private sealed record ProblemBody(string? Type, string? Title, string? Detail, Dictionary<string, string[]>? Errors);
}
