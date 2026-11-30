namespace Ledgerline.Web.Api;

// Small copies of the gateway's JSON shapes (docs/specs/accounts.md section 3). The UI never references a service
// project or Contracts. Names are camelCase on the wire; amounts are long minor units plus an ISO 4217 code.

/// <summary>An account as returned by <c>GET /api/accounts</c> and <c>POST /api/accounts</c>.</summary>
public sealed record Account(Guid Id, Guid? OwnerId, string Type, string Currency, string Status,
    long BalanceMinor, long HeldMinor, int Version, DateTimeOffset OpenedAt);

/// <summary>Body of <c>POST /api/accounts</c>.</summary>
public sealed record OpenAccountRequest(string Type, string Currency);
