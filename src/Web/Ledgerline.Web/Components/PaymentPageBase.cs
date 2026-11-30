using Ledgerline.Web.Api;
using Microsoft.AspNetCore.Components;

namespace Ledgerline.Web.Components;

/// <summary>
/// The part the top-up and transfer pages share: load the caller's wallets, read the wallet and the amount, send the
/// payment with one idempotency key per user action, then follow it with <see cref="PaymentPoller"/> until it is final.
/// No business rules: the API validates, and the page shows what it answers.
/// </summary>
public abstract class PaymentPageBase : ApiPageBase
{
    [Inject]
    protected PaymentPoller Poller { get; set; } = null!;

    protected IReadOnlyList<Account>? Wallets { get; private set; }

    /// <summary>The wallet picked in the form (the first one until the user picks another).</summary>
    protected Guid WalletId { get; set; }

    /// <summary>The amount in minor units, or null while the text is empty or cannot be read.</summary>
    protected long? Amount { get; set; }

    protected string? AmountError { get; private set; }

    /// <summary>The payment as last seen: the answer to the POST, then what the poller found.</summary>
    protected Payment? Payment { get; private set; }

    /// <summary>True when the 30 s limit passed with the payment not final.</summary>
    protected bool TimedOut { get; private set; }

    protected bool CanRefresh => Payment is not null && !PaymentPoller.IsFinal(Payment.Status) && !Busy;

    protected override Task OnInitializedAsync() => GuardAsync(async () =>
    {
        Wallets = await Api.ListAccountsAsync(Disposed);
        WalletId = Wallets.Count > 0 ? Wallets[0].Id : Guid.Empty;
    });

    /// <summary>
    /// Reads the wallet and the amount from the form. The only thing stopped here is an amount that cannot be sent as a
    /// number; whether it is allowed is for the API. Returns false while a send is running.
    /// </summary>
    protected bool TryReadForm(out Account wallet, out long amount)
    {
        wallet = Wallets?.FirstOrDefault(candidate => candidate.Id == WalletId)!;
        amount = Amount.GetValueOrDefault();
        AmountError = Amount is null ? "Enter an amount such as 12.50: digits, a dot and at most two decimals." : null;
        return !Busy && wallet is not null && Amount is not null;
    }

    /// <summary>Creates the payment with the action's idempotency key, shows it at once, then polls it to a final status.</summary>
    protected Task SendAsync(IdempotentAction action, Func<string, CancellationToken, Task<Payment>> create) => GuardAsync(async () =>
    {
        Payment = null;
        TimedOut = false;
        Payment = await action.RunAsync(key => create(key, Disposed));
        StateHasChanged();
        await PollAsync(Payment);
    });

    /// <summary>Asks for the payment once more and, when it is still not final, polls for another 30 s.</summary>
    protected Task RefreshAsync() => Payment is null ? Task.CompletedTask : GuardAsync(async () =>
    {
        Payment = await Api.GetPaymentAsync(Payment.Id, Disposed);
        TimedOut = false;
        await PollAsync(Payment);
    });

    private async Task PollAsync(Payment payment)
    {
        var result = await Poller.WaitForFinalAsync(payment, Disposed);
        Payment = result.Payment;
        TimedOut = result.TimedOut;
    }
}
