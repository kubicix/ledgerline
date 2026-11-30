using System.Text.Json.Serialization;

namespace Ledgerline.Web.Api;

// Small copies of the gateway's JSON shapes (docs/specs/accounts.md section 3). The UI never references a service
// project or Contracts. Names are camelCase on the wire; amounts are long minor units plus an ISO 4217 code.

/// <summary>An account as returned by <c>GET /api/accounts</c> and <c>POST /api/accounts</c>.</summary>
public sealed record Account(Guid Id, Guid? OwnerId, string Type, string Currency, string Status,
    long BalanceMinor, long HeldMinor, int Version, DateTimeOffset OpenedAt);

/// <summary>Body of <c>POST /api/accounts</c>.</summary>
public sealed record OpenAccountRequest(string Type, string Currency);

/// <summary>Body of <c>POST /api/topups</c>. <paramref name="CardToken"/> is an opaque test token understood by the bank simulator.</summary>
public sealed record TopUpRequest(Guid AccountId, long AmountMinor, string Currency, string? CardToken);

/// <summary>Body of <c>POST /api/transfers</c>.</summary>
public sealed record TransferRequest(Guid FromAccountId, Guid ToAccountId, long AmountMinor, string Currency);

/// <summary>A payment as returned by <c>POST /api/topups</c>, <c>POST /api/transfers</c> and <c>GET /api/payments/{id}</c> (docs/specs/payments.md section 3).</summary>
public sealed record Payment(Guid Id, string Kind, string Status, long AmountMinor, string Currency, Guid? SourceAccountId,
    Guid DestinationAccountId, string? CaptureMode, long CapturedMinor, long RefundedMinor, string? FailureReason,
    DateTimeOffset? AuthorizationExpiresAt, DateTimeOffset? ReconciledAt, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt,
    IReadOnlyList<PaymentTimelineEntry> Timeline);

/// <summary>One saga step of a payment: <c>RiskCheck</c>, <c>LedgerCredit</c>, ... with its outcome.</summary>
public sealed record PaymentTimelineEntry(string Step, string Outcome, DateTimeOffset At);

/// <summary>Body of <c>POST /api/payments</c> (a customer pays a merchant). <paramref name="CaptureMode"/> is <c>Manual</c> or <c>Automatic</c>.</summary>
public sealed record CreatePaymentRequest(Guid CustomerAccountId, Guid MerchantAccountId, long AmountMinor, string Currency, string CaptureMode);

/// <summary>Body of <c>POST /api/payments/{id}/capture</c> for a partial capture; a full capture sends no body.</summary>
public sealed record CapturePaymentRequest(long AmountMinor);

/// <summary>Body of <c>POST /api/payments/{id}/refunds</c>.</summary>
public sealed record CreateRefundRequest(long AmountMinor);

/// <summary>A refund of a captured payment (<c>Status</c>: <c>Processing</c>, <c>Completed</c> or <c>Failed</c>).</summary>
public sealed record Refund(Guid Id, Guid PaymentId, long AmountMinor, string Status, string? FailureReason, DateTimeOffset CreatedAt);

/// <summary>The envelope of the list endpoints: one page, newest first, and the cursor of the next page (null on the last).</summary>
public sealed record Page<T>(IReadOnlyList<T> Items, string? NextCursor);

/// <summary>One statement line of <c>GET /api/accounts/{id}/entries</c> (docs/specs/accounts.md section 3), newest first as the API returns them.</summary>
public sealed record AccountEntry(Guid JournalEntryId, string EntryType, string Direction, long AmountMinor, string Currency,
    long BalanceAfterMinor, Guid PaymentId, DateTimeOffset PostedAt);

/// <summary>A notification of <c>GET /api/notifications</c> (docs/specs/notifications.md section 4). The API returns no recipient address.</summary>
public sealed record Notification(Guid Id, string Template, Guid? PaymentId, string Status, string Subject, DateTimeOffset CreatedAt, DateTimeOffset? SentAt);

/// <summary>A risk rule of <c>GET /api/risk/rules</c>. Only the parameters that apply to the rule's code are not null (docs/specs/risk.md section 5).</summary>
public sealed record RiskRule(Guid Id, string Code, string? Kind, string? Currency, long? ThresholdMinor, int? MaxCount, int? WindowSeconds, bool Enabled);

/// <summary>The envelope of <c>GET /api/risk/rules</c>: <c>{ "items": [...] }</c> without a cursor.</summary>
public sealed record RiskRuleList(IReadOnlyList<RiskRule> Items);

/// <summary>
/// Body of <c>PUT /api/risk/rules/{id}</c>. The API wants parameters that do not apply to the rule's code to be null, so
/// they are left out of the JSON instead of being sent as null or zero: use <see cref="ForThreshold"/> or <see cref="ForVelocity"/>.
/// </summary>
public sealed record RiskRuleUpdate(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? ThresholdMinor,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? MaxCount,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? WindowSeconds,
    bool Enabled)
{
    /// <summary>The body for an amount rule (<c>MaxSingleAmount</c>, <c>DailyAmountLimit</c>): <c>{ "thresholdMinor", "enabled" }</c>.</summary>
    public static RiskRuleUpdate ForThreshold(long thresholdMinor, bool enabled) => new(thresholdMinor, null, null, enabled);

    /// <summary>The body for the velocity rule: <c>{ "maxCount", "windowSeconds", "enabled" }</c>.</summary>
    public static RiskRuleUpdate ForVelocity(int maxCount, int windowSeconds, bool enabled) => new(null, maxCount, windowSeconds, enabled);
}

/// <summary>A reconciliation run (docs/specs/reconciliation.md section 5). <paramref name="BusinessDate"/> is the API's <c>yyyy-MM-dd</c> text, kept as text.</summary>
public sealed record ReconciliationRun(Guid RunId, string BusinessDate, string Status, int Matched, int Mismatched, bool InputsIncomplete,
    string? Error, DateTimeOffset StartedAt, DateTimeOffset? CompletedAt);

/// <summary>Body of <c>POST /api/reconciliation/runs</c>. The date text goes to the API as typed; the API validates it.</summary>
public sealed record StartRunRequest(string? BusinessDate);

/// <summary>The <c>202</c> answer of <c>POST /api/reconciliation/runs</c>.</summary>
public sealed record StartRunResponse(string BusinessDate);

/// <summary>One mismatch of <c>GET /api/reconciliation/runs/{date}/items</c>. Amounts and currency are null when that side has no record.</summary>
public sealed record MismatchItem(string Code, string Reference, long? BankAmountMinor, long? LedgerAmountMinor, string? Currency);

/// <summary><c>GET /api/ledger/trial-balance</c> (admin): per currency, the sum of all account balances, which the API keeps at zero.</summary>
public sealed record TrialBalance(DateTimeOffset AsOf, IReadOnlyList<TrialBalanceCurrency> Currencies);

public sealed record TrialBalanceCurrency(string Currency, long SumOfBalancesMinor, int Accounts, int JournalEntries);
