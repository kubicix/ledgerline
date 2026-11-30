using Ledgerline.Web.Auth;

namespace Ledgerline.Web.Tests;

public class InMemoryTokenStoreTests
{
    private const string Session = "session-1";
    private static readonly UserTokens Fresh = new("access-2", "refresh-2", DateTimeOffset.UnixEpoch.AddHours(1));
    private static readonly UserTokens FromCookie = new("access-1", "refresh-1", DateTimeOffset.UnixEpoch);

    [Fact]
    public void TrySeed_adds_tokens_for_an_unknown_session()
    {
        var store = new InMemoryTokenStore();

        store.TrySeed(Session, FromCookie).ShouldBeTrue();

        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(FromCookie);
    }

    [Fact]
    public void TrySeed_does_not_overwrite_an_existing_entry()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, Fresh);

        store.TrySeed(Session, FromCookie).ShouldBeFalse();

        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(Fresh);
    }

    [Fact]
    public void TrySeed_after_Remove_is_refused()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, Fresh);
        store.Remove(Session);

        store.TrySeed(Session, FromCookie).ShouldBeFalse();

        store.TryGet(Session, out _).ShouldBeFalse();
    }

    [Fact]
    public void Set_after_Remove_does_not_revive_an_ended_session()
    {
        var store = new InMemoryTokenStore();
        store.Remove(Session);

        store.Set(Session, Fresh);

        store.TryGet(Session, out _).ShouldBeFalse();
    }
}
