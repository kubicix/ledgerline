using Ledgerline.Web.Api;
using Microsoft.AspNetCore.Components;

namespace Ledgerline.Web.Components;

/// <summary>
/// What every page that calls the API needs: the client, the current problem, a busy flag, and one place for the error
/// rules. An <see cref="ApiProblemException"/> becomes <see cref="Problem"/> for <c>ProblemAlert</c>. A 401 from the gateway
/// is such a problem, not a redirect, so it cannot loop. An ended session (no usable token) is shown the same way, with the
/// "Log in again" link, and never navigates: the circuit of a page that is logging out stays alive through the logout
/// redirects, and a navigation started from it would replace the logout navigation.
/// </summary>
public abstract class ApiPageBase : ComponentBase, IDisposable
{
    // Status 401 so that ProblemAlert offers the "Log in again" link, as for a token the gateway rejected. Nothing was sent.
    private static readonly ApiProblemException SessionEnded = new(401, null, "Your session has ended", "Log in again to continue.", null);

    private readonly CancellationTokenSource disposedSource = new();

    protected ApiPageBase() => Disposed = disposedSource.Token;

    [Inject]
    protected LedgerlineApi Api { get; set; } = null!;

    [Inject]
    protected NavigationManager Navigation { get; set; } = null!;

    protected ApiProblemException? Problem { get; private set; }

    protected bool Busy { get; private set; }

    /// <summary>Cancelled when the page is disposed (the user left it); pass it to calls that may take long.</summary>
    // Read once at construction: the token of a disposed source cannot be read, and a call may finish after the page was left.
    protected CancellationToken Disposed { get; }

    /// <summary>Runs <paramref name="action"/>: clears the last problem, holds <see cref="Busy"/>, and applies the error rules.</summary>
    protected async Task GuardAsync(Func<Task> action)
    {
        Problem = null;
        Busy = true;
        try
        {
            await action();
        }
        catch (SessionExpiredException)
        {
            Problem = SessionEnded;
        }
        catch (ApiProblemException error)
        {
            Problem = error;
        }
        catch (OperationCanceledException) when (Disposed.IsCancellationRequested)
        {
            // The page was left while a call was running; nothing to show.
        }
        finally
        {
            Busy = false;
        }
    }

    public void Dispose()
    {
        disposedSource.Cancel();
        disposedSource.Dispose();
        GC.SuppressFinalize(this);
    }
}
