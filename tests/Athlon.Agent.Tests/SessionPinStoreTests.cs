using Athlon.Agent.App.Services;

namespace Athlon.Agent.Tests;

public sealed class SessionPinStoreTests
{
    [Fact]
    public void Toggle_PinsThenUnpins()
    {
        var path = Path.Combine(Path.GetTempPath(), "athlon-pins-" + Guid.NewGuid().ToString("N"), "session-pins.json");
        var store = new SessionPinStore(path);

        Assert.True(store.Toggle("s1"));
        Assert.True(store.IsPinned("s1"));
        Assert.False(store.Toggle("s1"));
        Assert.False(store.IsPinned("s1"));
    }
}
