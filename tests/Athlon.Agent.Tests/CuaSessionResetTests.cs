using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers <c>cua_reset</c>'s contract: program handles are discarded, application approvals are not.
///
/// The two lifetimes are different and conflating them is a real hazard in both directions. Clearing
/// grants on reset would silently withdraw consent the user gave (and re-prompt them), while keeping
/// handles would leave an <c>app-3</c> that resolves to a different application after the counter is
/// reused. These tests pin the split so a future refactor cannot quietly merge the two stores.
/// </summary>
public sealed class CuaSessionResetTests
{
    [Fact]
    public void Clear_DropsAppsWindowsAndSnapshots()
    {
        var session = new CuaSessionHandles();
        var app = session.GetOrAddApp("工银e办公", "工银e办公", null);
        session.GetOrAddWindow(app, 459554, 19696);
        session.SetSnapshot(app.Id, null, "frame_1", "工银e办公", "工银e办公");

        Assert.NotEmpty(session.Apps);
        Assert.NotEmpty(session.Windows);

        session.Clear();

        Assert.Empty(session.Apps);
        Assert.Empty(session.Windows);
        Assert.Null(session.LatestSnapshot(app.Id));
        Assert.Null(session.FindSnapshot("snap-1"));
    }

    [Fact]
    public void Clear_RestartsHandleNumbering()
    {
        // A reset must not leave old ids resolvable to new objects: a transcript holding "app-3" would
        // otherwise point at a different application after the next selection.
        var session = new CuaSessionHandles();
        session.AddApp("first", "first.exe", null);
        session.AddApp("second", "second.exe", null);

        session.Clear();

        var next = session.AddApp("third", "third.exe", null);
        Assert.Equal("app-1", next.Id);
    }

    [Fact]
    public async Task Clear_DoesNotTouchApplicationGrants()
    {
        // The grant store lives outside CuaSessionHandles precisely so a reset cannot reach it.
        var grants = new InMemoryCuaApplicationGrantStore();
        await grants.RecordAsync("工银e办公", "ICBC_OA", CuaGrantDecision.Allowed);

        var session = new CuaSessionHandles();
        session.GetOrAddApp("工银e办公", "工银e办公", null);
        session.Clear();

        Assert.Equal(CuaGrantDecision.Allowed, await grants.DecideAsync("工银e办公"));
        Assert.Single(await grants.ListAsync());
    }

    [Fact]
    public async Task Revoke_RemovesOnlyTheNamedGrant()
    {
        // The mirror-image hazard: a refusal must survive too, and revoking one app must not clear
        // the others — that is the difference between "reset the run" and "reset the approvals".
        var grants = new InMemoryCuaApplicationGrantStore();
        await grants.RecordAsync("app-a", "A", CuaGrantDecision.Allowed);
        await grants.RecordAsync("app-b", "B", CuaGrantDecision.Denied);

        await grants.RevokeAsync("app-a");

        Assert.Equal(CuaGrantDecision.Unknown, await grants.DecideAsync("app-a"));
        Assert.Equal(CuaGrantDecision.Denied, await grants.DecideAsync("app-b"));
    }

    [Fact]
    public void Clear_OnAnEmptySessionIsHarmless()
    {
        // Reset is a recovery call; it must be safe to issue when nothing was ever selected.
        var session = new CuaSessionHandles();

        session.Clear();

        Assert.Empty(session.Apps);
        Assert.Empty(session.Windows);
    }
}
