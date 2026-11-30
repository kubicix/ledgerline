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
