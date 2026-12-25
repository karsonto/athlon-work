using Athlon.Agent.App.Services;
using Athlon.Agent.Core;

namespace Athlon.Agent.Tests;

public sealed class SessionSwitchResidentPaintTests
{
    [Fact]
    public void CanPaintFirst_requires_fast_switch_cached_session_and_resident_ui()
    {
        Assert.True(SessionSwitchResidentPaint.CanPaintFirst(true, true, true));
        Assert.False(SessionSwitchResidentPaint.CanPaintFirst(false, true, true));
        Assert.False(SessionSwitchResidentPaint.CanPaintFirst(true, false, true));
        Assert.False(SessionSwitchResidentPaint.CanPaintFirst(true, true, false));
    }

    [Fact]
    public void CanSkipHydrate_keeps_resident_paint_when_disk_page_matches()
    {
        var page = new[] { ChatMessage.Create(MessageRole.User, "hello") };

        Assert.True(SessionSwitchResidentPaint.CanSkipHydrate(true, false, page, page));
        Assert.False(SessionSwitchResidentPaint.CanSkipHydrate(false, false, page, page));
        Assert.False(SessionSwitchResidentPaint.CanSkipHydrate(true, true, page, page));
        Assert.False(SessionSwitchResidentPaint.CanSkipHydrate(
            true,
            false,
            page,
            [ChatMessage.Create(MessageRole.User, "changed")]));
    }
}
