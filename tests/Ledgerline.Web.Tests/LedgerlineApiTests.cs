using System.Net;
using Ledgerline.Web.Api;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.Extensions.DependencyInjection;

namespace Ledgerline.Web.Tests;

public class LedgerlineApiTests
{
    private const string AccountId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e90";
    private const string PaymentId = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e50";

    [Fact]
    public async Task Client_resolved_through_di_sends_the_bearer_token_of_the_circuit_session()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[" + StubGateway.AccountJson(AccountId, "TRY", 12345, 500) + "]"));
        var tokens = new FakeTokenProvider(session => "access-of-" + session);
        await using var provider = Build(gateway, tokens);
        using var scope = provider.CreateScope();
        Authenticate(scope, "sid-1");

        var accounts = await scope.ServiceProvider.GetRequiredService<LedgerlineApi>().ListAccountsAsync(TestContext.Current.CancellationToken);

        var account = accounts.ShouldHaveSingleItem();
        account.ShouldBe(new Account(Guid.Parse(AccountId), Guid.Parse("8f14e45f-ceea-467f-a9d1-3a1b2c3d4e5f"), "CustomerWallet", "TRY", "Active",
            12345, 500, 1, DateTimeOffset.Parse("2026-11-13T10:15:30Z", System.Globalization.CultureInfo.InvariantCulture)));
        gateway.Requests.ShouldHaveSingleItem().Authorization.ShouldBe("Bearer access-of-sid-1");
        tokens.Asked.ShouldBe(["sid-1"]);
    }

    [Fact]
    public async Task Two_circuits_each_send_their_own_session_token()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"));
        await using var provider = Build(gateway, new FakeTokenProvider(session => "access-of-" + session));
        using var first = provider.CreateScope();
        using var second = provider.CreateScope();
        Authenticate(first, "sid-1");
        Authenticate(second, "sid-2");

        await second.ServiceProvider.GetRequiredService<LedgerlineApi>().ListAccountsAsync(TestContext.Current.CancellationToken);
        await first.ServiceProvider.GetRequiredService<LedgerlineApi>().ListAccountsAsync(TestContext.Current.CancellationToken);

        gateway.Requests.Select(request => request.Authorization).ShouldBe(["Bearer access-of-sid-2", "Bearer access-of-sid-1"]);
    }

    [Fact]
    public async Task Session_without_a_token_sends_no_request_and_throws_session_expired()
    {
        var gateway = new StubGateway();
        await using var provider = Build(gateway, new FakeTokenProvider(_ => null));
        using var scope = provider.CreateScope();
        Authenticate(scope, "sid-1");

        await Should.ThrowAsync<SessionExpiredException>(() => scope.ServiceProvider.GetRequiredService<LedgerlineApi>().ListAccountsAsync(TestContext.Current.CancellationToken));

        gateway.Requests.ShouldBeEmpty();
    }

    [Fact]
    public async Task User_without_a_session_id_sends_no_request_and_throws_session_expired()
    {
        var gateway = new StubGateway();
        var tokens = new FakeTokenProvider(_ => "access");
        await using var provider = Build(gateway, tokens);
        using var scope = provider.CreateScope();
        Authenticate(scope, null);

        await Should.ThrowAsync<SessionExpiredException>(() => scope.ServiceProvider.GetRequiredService<LedgerlineApi>().ListAccountsAsync(TestContext.Current.CancellationToken));

        gateway.Requests.ShouldBeEmpty();
        tokens.Asked.ShouldBeEmpty();
    }

    [Fact]
    public async Task Gateway_401_is_a_non_retryable_problem_and_not_an_expired_session()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Status(HttpStatusCode.Unauthorized));
        var api = Client(gateway);

        var error = await Should.ThrowAsync<ApiProblemException>(() => api.ListAccountsAsync(TestContext.Current.CancellationToken));

        error.Status.ShouldBe(401);
        error.Title.ShouldBe("The API did not accept your session");
        error.IsRetryable.ShouldBeFalse();
        gateway.Requests.ShouldHaveSingleItem();
    }

    [Fact]
    public async Task Gateway_403_without_a_body_is_a_problem_not_a_login()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Status(HttpStatusCode.Forbidden));
        var api = Client(gateway);

        var error = await Should.ThrowAsync<ApiProblemException>(() => api.ListAccountsAsync(TestContext.Current.CancellationToken));

        error.Status.ShouldBe(403);
        error.Title.ShouldBe("Forbidden");
        error.IsRetryable.ShouldBeFalse();
    }

    [Fact]
    public async Task Problem_details_are_mapped_with_field_errors()
    {
        var gateway = new StubGateway().OnPost("/api/accounts", StubGateway.Problem(HttpStatusCode.BadRequest, """
            {"type":"urn:ledgerline:problem:validation-failed","title":"One or more validation errors occurred.","status":400,
             "errors":{"currency":["Unsupported currency."],"type":["Account type is not available for this caller."]},"traceId":"00-abc"}
            """));
        var api = Client(gateway);

        var error = await Should.ThrowAsync<ApiProblemException>(() => api.OpenAccountAsync(new OpenAccountRequest("MerchantWallet", "XXX"), "key-1", TestContext.Current.CancellationToken));

        error.Status.ShouldBe(400);
        error.Code.ShouldBe("validation-failed");
        error.Title.ShouldBe("One or more validation errors occurred.");
        error.Errors["currency"].ShouldBe(["Unsupported currency."]);
        error.Errors["type"].ShouldBe(["Account type is not available for this caller."]);
        error.IsRetryable.ShouldBeFalse();
    }

    [Fact]
    public async Task Problem_with_a_detail_exposes_title_and_detail()
    {
        var gateway = new StubGateway().OnPost("/api/accounts", StubGateway.Problem(HttpStatusCode.Conflict, """
            {"type":"urn:ledgerline:problem:invalid-state","title":"Invalid state","status":409,"detail":"An account with this type and currency already exists."}
            """));
        var api = Client(gateway);

        var error = await Should.ThrowAsync<ApiProblemException>(() => api.OpenAccountAsync(new OpenAccountRequest("CustomerWallet", "TRY"), "key-1", TestContext.Current.CancellationToken));

        (error.Status, error.Code, error.Title, error.Detail).ShouldBe((409, "invalid-state", "Invalid state", "An account with this type and currency already exists."));
        error.Errors.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("request-in-progress", 409, true)]
    [InlineData("rate-limited", 429, true)]
    [InlineData("idempotency-key-reused", 422, false)]
    [InlineData("invalid-state", 409, false)]
    [InlineData("unexpected-error", 500, true)]
    public async Task Only_transient_problems_are_retryable(string code, int status, bool retryable)
    {
        var gateway = new StubGateway().OnPost("/api/accounts", StubGateway.Problem((HttpStatusCode)status,
            $$"""{"type":"urn:ledgerline:problem:{{code}}","title":"T","status":{{status}}}"""));

        var error = await Should.ThrowAsync<ApiProblemException>(() => Client(gateway).OpenAccountAsync(new OpenAccountRequest("CustomerWallet", "TRY"), "key-1", TestContext.Current.CancellationToken));

        error.IsRetryable.ShouldBe(retryable);
    }

    [Fact]
    public async Task Non_problem_error_body_becomes_a_generic_problem_without_the_body()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", () => new HttpResponseMessage(HttpStatusCode.BadGateway)
        {
            Content = new StringContent("<html>upstream secret-stack-trace</html>", System.Text.Encoding.UTF8, "text/html")
        });
        var api = Client(gateway);

        var error = await Should.ThrowAsync<ApiProblemException>(() => api.ListAccountsAsync(TestContext.Current.CancellationToken));

        error.Status.ShouldBe(502);
        error.Title.ShouldBe("Request failed");
        error.Detail.ShouldBe("The server answered with HTTP 502.");
        error.IsRetryable.ShouldBeTrue();
        error.Message.ShouldNotContain("secret-stack-trace");
    }

    [Fact]
    public async Task Malformed_problem_body_becomes_a_generic_problem()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Problem(HttpStatusCode.BadRequest, "{not json"));

        var error = await Should.ThrowAsync<ApiProblemException>(() => Client(gateway).ListAccountsAsync(TestContext.Current.CancellationToken));

        (error.Status, error.Title).ShouldBe((400, "Request failed"));
        error.Message.ShouldNotContain("not json");
    }

    [Fact]
    public async Task Unreachable_gateway_is_a_retryable_problem()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Throw(new HttpRequestException("Connection refused")));

        var error = await Should.ThrowAsync<ApiProblemException>(() => Client(gateway).ListAccountsAsync(TestContext.Current.CancellationToken));

        error.Status.ShouldBe(0);
        error.Title.ShouldBe("The server could not be reached");
        error.IsRetryable.ShouldBeTrue();
    }

    [Fact]
    public async Task Cancelled_call_still_throws_cancellation()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"));
        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Should.ThrowAsync<OperationCanceledException>(() => Client(gateway).ListAccountsAsync(cancellation.Token));
    }

    [Fact]
    public async Task Open_account_posts_the_request_with_the_idempotency_key()
    {
        var gateway = new StubGateway().OnPost("/api/accounts", StubGateway.Json(HttpStatusCode.Created, StubGateway.AccountJson(AccountId, "EUR", 0)));
        var api = Client(gateway);

        var account = await api.OpenAccountAsync(new OpenAccountRequest("CustomerWallet", "EUR"), "key-abc_123", TestContext.Current.CancellationToken);

        account.Currency.ShouldBe("EUR");
        var request = gateway.Requests.ShouldHaveSingleItem();
        request.Method.ShouldBe(HttpMethod.Post);
        request.IdempotencyKey.ShouldBe("key-abc_123");
        request.Body.ShouldBe("""{"type":"CustomerWallet","currency":"EUR"}""");
        request.Authorization.ShouldBe("Bearer access");
    }

    [Fact]
    public async Task A_get_sends_no_idempotency_key()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "[]"));

        await Client(gateway).ListAccountsAsync(TestContext.Current.CancellationToken);

        gateway.Requests.ShouldHaveSingleItem().IdempotencyKey.ShouldBeNull();
    }

    [Fact]
    public async Task Success_with_an_empty_body_is_a_generic_problem_with_the_status()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Status(HttpStatusCode.OK));

        var error = await Should.ThrowAsync<ApiProblemException>(() => Client(gateway).ListAccountsAsync(TestContext.Current.CancellationToken));

        (error.Status, error.Title).ShouldBe((200, "Request failed"));
    }

    [Fact]
    public async Task Success_with_a_malformed_json_body_is_a_generic_problem_without_the_body()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", StubGateway.Json(HttpStatusCode.OK, "{not json"));

        var error = await Should.ThrowAsync<ApiProblemException>(() => Client(gateway).ListAccountsAsync(TestContext.Current.CancellationToken));

        (error.Status, error.Title).ShouldBe((200, "Request failed"));
        error.Message.ShouldNotContain("not json");
    }

    [Fact]
    public async Task Success_with_a_body_of_the_wrong_media_type_is_a_generic_problem()
    {
        var gateway = new StubGateway().OnGet("/api/accounts", () => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("<html></html>", System.Text.Encoding.UTF8, "text/html")
        });

        var error = await Should.ThrowAsync<ApiProblemException>(() => Client(gateway).ListAccountsAsync(TestContext.Current.CancellationToken));

        error.Status.ShouldBe(200);
    }

    [Fact]
    public async Task Create_top_up_posts_the_body_with_the_key_and_reads_the_payment()
    {
        var gateway = new StubGateway().OnPost("/api/topups", StubGateway.Json(HttpStatusCode.Accepted, StubGateway.PaymentJson(PaymentId, "Processing")));

        var payment = await Client(gateway).CreateTopUpAsync(new TopUpRequest(Guid.Parse(AccountId), 1250, "TRY", "tok_ok"), "key-1", TestContext.Current.CancellationToken);

        payment.Id.ShouldBe(Guid.Parse(PaymentId));
        (payment.Kind, payment.Status, payment.AmountMinor, payment.Currency, payment.SourceAccountId).ShouldBe(("TopUp", "Processing", 1250L, "TRY", null));
        payment.FailureReason.ShouldBeNull();
        payment.Timeline.ShouldHaveSingleItem().Step.ShouldBe("RiskCheck");
        var request = gateway.Requests.ShouldHaveSingleItem();
        request.IdempotencyKey.ShouldBe("key-1");
        request.Body.ShouldBe($$"""{"accountId":"{{AccountId}}","amountMinor":1250,"currency":"TRY","cardToken":"tok_ok"}""");
    }

    [Fact]
    public async Task Create_transfer_posts_the_body_with_the_key()
    {
        var gateway = new StubGateway().OnPost("/api/transfers", StubGateway.Json(HttpStatusCode.Accepted, StubGateway.PaymentJson(PaymentId, "Processing", kind: "Transfer", sourceId: AccountId)));
        var to = "0193a7f2-6c1e-7b3a-9d2e-5f8a1c4b7e99";

        var payment = await Client(gateway).CreateTransferAsync(new TransferRequest(Guid.Parse(AccountId), Guid.Parse(to), 500, "EUR"), "key-2", TestContext.Current.CancellationToken);

        payment.SourceAccountId.ShouldBe(Guid.Parse(AccountId));
        var request = gateway.Requests.ShouldHaveSingleItem();
        request.IdempotencyKey.ShouldBe("key-2");
        request.Body.ShouldBe($$"""{"fromAccountId":"{{AccountId}}","toAccountId":"{{to}}","amountMinor":500,"currency":"EUR"}""");
    }

    [Fact]
    public async Task Get_payment_reads_the_failure_reason_and_sends_no_key()
    {
        var gateway = new StubGateway().OnGet("/api/payments/" + PaymentId, StubGateway.Json(HttpStatusCode.OK, StubGateway.PaymentJson(PaymentId, "Failed", failureReason: "Insufficient funds.")));

        var payment = await Client(gateway).GetPaymentAsync(Guid.Parse(PaymentId), TestContext.Current.CancellationToken);

        (payment.Status, payment.FailureReason).ShouldBe(("Failed", "Insufficient funds."));
        gateway.Requests.ShouldHaveSingleItem().IdempotencyKey.ShouldBeNull();
    }

    internal static LedgerlineApi Client(StubGateway gateway)
    {
        var provider = Build(gateway, new FakeTokenProvider(_ => "access"));
        var scope = provider.CreateScope();
        Authenticate(scope, "sid-1");
        return scope.ServiceProvider.GetRequiredService<LedgerlineApi>();
    }

    private static ServiceProvider Build(StubGateway gateway, FakeTokenProvider tokens)
    {
        var services = new ServiceCollection();
        services.AddSingleton<Ledgerline.Web.Auth.IUserTokenProvider>(tokens);
        services.AddScoped<AuthenticationStateProvider, StubAuthentication>();
        services.AddLedgerlineApi(new Uri("http://gateway.test")).ConfigurePrimaryHttpMessageHandler(() => gateway);
        return services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true });
    }

    private static void Authenticate(IServiceScope scope, string? sessionId) =>
        ((StubAuthentication)scope.ServiceProvider.GetRequiredService<AuthenticationStateProvider>()).Sid = sessionId;
}
