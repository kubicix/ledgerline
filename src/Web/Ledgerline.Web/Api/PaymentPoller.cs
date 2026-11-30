namespace Ledgerline.Web.Api;

/// <summary>What <see cref="PaymentPoller"/> found: the last payment it saw, and whether the time limit ended the wait.</summary>
public sealed record PollResult(Payment Payment, bool TimedOut);

/// <summary>
/// Waits for a payment to reach a final status by asking <c>GET /api/payments/{id}</c> every 500 ms, for at most 30 s.
/// Time comes from the injected <see cref="TimeProvider"/> (tests move a fake clock), and the wait ends with the
/// <see cref="CancellationToken"/> (a page cancels it when it is disposed). Running out of time is not an error: the
/// last payment seen comes back with <see cref="PollResult.TimedOut"/> set. A transport error or a 5xx answer is
/// retried on the next tick within the same 30 s; any other problem (a 404, a 403) is thrown as
/// <see cref="ApiProblemException"/>.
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
    public async Task<PollResult> WaitForFinalAsync(Payment payment, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(payment);
        var started = time.GetTimestamp();
        var last = payment;
        while (!IsFinal(last.Status))
        {
            if (time.GetElapsedTime(started) >= Limit) return new PollResult(last, TimedOut: true);
            await Task.Delay(Interval, time, ct);
            try
            {
                last = await api.GetPaymentAsync(payment.Id, ct);
            }
            catch (ApiProblemException error) when (error.Status is 0 or >= 500)
            {
                // Transient: ask again on the next tick, still inside the 30 s.
            }
        }

        return new PollResult(last, TimedOut: false);
    }
}
