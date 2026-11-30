using System.Net;
using System.Text.RegularExpressions;
using Ledgerline.Web.Api;

namespace Ledgerline.Web.Tests;

public partial class IdempotentActionTests
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")]
    private static partial Regex ValidKey();

    [Fact]
    public async Task Key_is_valid_for_the_idempotency_header()
    {
        var action = new IdempotentAction();

        var key = await action.RunAsync(key => Task.FromResult(key));

        ValidKey().IsMatch(key).ShouldBeTrue(key);
    }

    [Fact]
    public async Task Successful_action_gets_a_fresh_key_next_time()
    {
        var action = new IdempotentAction();

        var first = await action.RunAsync(key => Task.FromResult(key));
        var second = await action.RunAsync(key => Task.FromResult(key));

        second.ShouldNotBe(first);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(503, null)]
    [InlineData(502, null)]
    [InlineData(429, "rate-limited")]
    [InlineData(409, "request-in-progress")]
    public async Task Transient_failure_keeps_the_key_for_the_retry(int status, string? code)
    {
        var action = new IdempotentAction();
        var keys = new List<string>();

        await Should.ThrowAsync<ApiProblemException>(() => action.RunAsync<int>(key => Fail(keys, key, Problem(status, code))));
        await action.RunAsync(key =>
        {
            keys.Add(key);
            return Task.FromResult(1);
        });

        keys[1].ShouldBe(keys[0]);
    }

    [Fact]
    public async Task Unreadable_success_answer_keeps_the_key_because_the_server_accepted_the_request()
    {
        var action = new IdempotentAction();
        var keys = new List<string>();

        // The client maps a 2xx answer with a body it cannot read to a generic problem with the 2xx status.
        await Should.ThrowAsync<ApiProblemException>(() => action.RunAsync<int>(key => Fail(keys, key, Problem(200, null))));
        await action.RunAsync(key =>
        {
            keys.Add(key);
            return Task.FromResult(1);
        });

        keys[1].ShouldBe(keys[0]);
    }

    [Theory]
    [InlineData(400, "validation-failed")]
    [InlineData(403, "forbidden")]
    [InlineData(409, "invalid-state")]
    [InlineData(422, "idempotency-key-reused")]
    public async Task Final_problem_resolves_the_action_so_the_next_one_gets_a_fresh_key(int status, string code)
    {
        var action = new IdempotentAction();
        var keys = new List<string>();

        await Should.ThrowAsync<ApiProblemException>(() => action.RunAsync<int>(key => Fail(keys, key, Problem(status, code))));
        await action.RunAsync(key =>
        {
            keys.Add(key);
            return Task.FromResult(1);
        });

        keys[1].ShouldNotBe(keys[0]);
    }

    [Fact]
    public async Task Expired_session_keeps_the_key()
    {
        var action = new IdempotentAction();
        var keys = new List<string>();

        await Should.ThrowAsync<SessionExpiredException>(() => action.RunAsync<int>(key => Fail(keys, key, new SessionExpiredException())));
        await action.RunAsync(key =>
        {
            keys.Add(key);
            return Task.FromResult(1);
        });

        keys[1].ShouldBe(keys[0]);
    }

    [Fact]
    public async Task Two_actions_never_share_a_key()
    {
        var first = new IdempotentAction();
        var second = new IdempotentAction();

        var one = await first.RunAsync(key => Task.FromResult(key));
        var two = await second.RunAsync(key => Task.FromResult(key));

        one.ShouldNotBe(two);
    }

    private static ApiProblemException Problem(int status, string? code) =>
        new(status, code is null ? null : "urn:ledgerline:problem:" + code, "T", null, null);

    private static Task<int> Fail(List<string> keys, string key, Exception error)
    {
        keys.Add(key);
        return Task.FromException<int>(error);
    }
}
