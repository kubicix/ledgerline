namespace Ledgerline.Web.Api;

/// <summary>What <see cref="PaymentPoller"/> found: the last payment it saw, and whether the time limit ended the wait.</summary>
public sealed record PollResult(Payment Payment, bool TimedOut);

/// <summary>What <see cref="PaymentPoller.WaitForRefundAsync"/> found: the last refund it saw, and whether the time limit ended the wait.</summary>
public sealed record RefundPollResult(Refund Refund, bool TimedOut);

/// <summary>
/// Waits for a payment to reach a final status by asking <c>GET /api/payments/{id}</c> every 500 ms, for at most 30 s.
/// Time comes from the injected <see cref="TimeProvider"/> (tests move a fake clock), and the wait ends with the
/// <see cref="CancellationToken"/> (a page cancels it when it is disposed). Running out of time is not an error: the
/// last payment seen comes back with <see cref="PollResult.TimedOut"/> set. A transport error or a 5xx answer is
/// retried on the next tick within the same 30 s; any other problem (a 404, a 403) is thrown as
/// <see cref="ApiProblemException"/>. A refund is followed the same way with <see cref="WaitForRefundAsync"/>.
/// </summary>
public sealed class PaymentPoller(LedgerlineApi api, TimeProvider time)
{
    public static readonly TimeSpan Interval = TimeSpan.FromMilliseconds(500);
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    // payments.md section 2. Captured is final for the saga (refunds may still follow).
    private static readonly HashSet<string> FinalStatuses = ["Completed", "Voided", "Compensated", "Rejected", "Failed", "ManualReview", "Captured"];

    /// <summary>True for a status after which the payment does not change by itself.</summary>
    public static bool IsFinal(string status) => FinalStatuses.Contains(status);

    /// <summary>
    /// Starts from <paramref name="payment"/> (the answer to the POST, or the last payment seen); a final one is returned
    /// at once without a request. Throws <see cref="OperationCanceledException"/> when <paramref name="ct"/> is cancelled.
    /// </summary>
    public Task<PollResult> WaitForFinalAsync(Payment payment, CancellationToken ct = default) => WaitForFinalAsync(payment, null, ct);

    /// <summary>
    /// As above, and a payment at one of <paramref name="alsoStopAt"/> ends the wait too. Those are statuses where a page
    /// stops waiting although the saga goes on (an <c>Authorized</c> manual-capture payment rests there until the merchant
    /// acts); it does not change <see cref="IsFinal"/>.
    /// </summary>
    public async Task<PollResult> WaitForFinalAsync(Payment payment, IReadOnlyCollection<string>? alsoStopAt, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payment);
        var (last, timedOut) = await PollAsync(payment, status => IsFinal(status.Status) || alsoStopAt?.Contains(status.Status) == true,
            token => api.GetPaymentAsync(payment.Id, token), ct);
        return new PollResult(last, timedOut);
    }

    /// <summary>
    /// Follows a refund (<c>Processing</c> until the bank and ledger finish) by asking the payment's refund list every 500 ms,
    /// for at most 30 s. A refund that is not <c>Processing</c> is returned at once without a request. The refund is found by
    /// id on the newest page (a new refund is the newest).
    /// </summary>
    public async Task<RefundPollResult> WaitForRefundAsync(Refund refund, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(refund);
        var (last, timedOut) = await PollAsync(refund, seen => seen.Status != "Processing", async token =>
        {
            var page = await api.ListRefundsAsync(refund.PaymentId, null, token);
            return page.Items.FirstOrDefault(candidate => candidate.Id == refund.Id) ?? refund;
        }, ct);
        return new RefundPollResult(last, timedOut);
    }

    private async Task<(T Last, bool TimedOut)> PollAsync<T>(T start, Func<T, bool> done, Func<CancellationToken, Task<T>> fetch, CancellationToken ct)
    {
        var started = time.GetTimestamp();
        var last = start;
        while (!done(last))
        {
            if (time.GetElapsedTime(started) >= Limit) return (last, true);
            await Task.Delay(Interval, time, ct);
            try
            {
                last = await fetch(ct);
            }
            catch (ApiProblemException error) when (error.Status is 0 or >= 500)
            {
                // Transient: ask again on the next tick, still inside the 30 s.
            }
        }

        return (last, false);
    }
}
