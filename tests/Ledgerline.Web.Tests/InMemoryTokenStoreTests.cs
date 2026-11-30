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
    public void Sign_in_Set_after_Remove_makes_the_session_usable_again()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, FromCookie);
        store.Remove(Session);

        store.Set(Session, Fresh);

        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(Fresh);
        store.TrySeed(Session, FromCookie).ShouldBeFalse();
    }

    [Fact]
    public void TryReplace_stores_the_refresh_only_over_the_expected_tokens()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, FromCookie);

        store.TryReplace(Session, FromCookie, Fresh).ShouldBeTrue();
        store.TryReplace(Session, FromCookie, new UserTokens("access-9", "refresh-9", DateTimeOffset.UnixEpoch)).ShouldBeFalse();

        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(Fresh);
    }

    [Fact]
    public void TryReplace_after_Remove_is_refused()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, FromCookie);
        store.Remove(Session);

        store.TryReplace(Session, FromCookie, Fresh).ShouldBeFalse();

        store.TryGet(Session, out _).ShouldBeFalse();
    }

    [Fact]
    public void TryEnd_over_the_expected_tokens_removes_them_and_ends_the_session()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, FromCookie);

        store.TryEnd(Session, FromCookie).ShouldBeTrue();

        store.TryGet(Session, out _).ShouldBeFalse();
        store.TrySeed(Session, FromCookie).ShouldBeFalse();
    }

    [Fact]
    public void TryEnd_over_other_tokens_changes_nothing()
    {
        var store = new InMemoryTokenStore();
        store.Set(Session, Fresh);

        store.TryEnd(Session, FromCookie).ShouldBeFalse();

        store.TryGet(Session, out var stored).ShouldBeTrue();
        stored.ShouldBe(Fresh);
        store.TryReplace(Session, Fresh, FromCookie).ShouldBeTrue();
    }

    [Fact]
    public void TryEnd_of_a_session_without_an_entry_changes_nothing()
    {
        var store = new InMemoryTokenStore();

        store.TryEnd(Session, FromCookie).ShouldBeFalse();

        store.TrySeed(Session, FromCookie).ShouldBeTrue();
    }
}
