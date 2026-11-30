namespace Ledgerline.Web.Api;

/// <summary>
/// One per kind of user action on a page (open a wallet, top up, ...). Gives the action a fresh Idempotency-Key and
/// keeps it while the action is unresolved, so a retry of the same action sends the same key. The key is dropped when
/// the action succeeded or ended in a problem the user has to correct; the next action then gets a new key. A reused
/// key with a different body answers 422, which is shown like any other problem and is never retried silently.
/// Not thread safe: use it from the component's dispatcher and ignore a second submit while one is running (a busy flag).
/// </summary>
public sealed class IdempotentAction
{
    private string? key;

    /// <summary>
    /// Runs <paramref name="send"/> with the pending key (a new one when the last action was resolved).
    /// The key is kept after a transport failure, a retryable problem (see <see cref="ApiProblemException.IsRetryable"/>),
    /// an expired session or a cancellation. It is dropped after success and after any other problem.
    /// </summary>
    public async Task<T> RunAsync<T>(Func<string, Task<T>> send)
    {
        ArgumentNullException.ThrowIfNull(send);
        key ??= Guid.NewGuid().ToString("N");
        try
        {
            var result = await send(key);
            key = null;
            return result;
        }
        catch (ApiProblemException error) when (!error.IsRetryable)
        {
            key = null;
            throw;
        }
    }
}
