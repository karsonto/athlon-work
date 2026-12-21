using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the hit test that lets a failed coordinate click downgrade to an element click.
///
/// The bug behind it: a run kept reissuing the same pixel after every <c>stale_frame</c> refusal —
/// eight identical failures in a row in the session logs — because nothing connected the coordinate
/// to the control it pointed at. Recovering the element makes the retry a different channel, one that
/// does not depend on the screenshot's geometry.
/// </summary>
public sealed class ComputerUseElementHitTestTests
{
    private const string Tree =
        """
        {"element_id":"ui_1","depth":0,"name":"win","image_bounds":{"x":0,"y":0,"width":800,"height":600}}
        {"element_id":"ui_2","parent_id":"ui_1","depth":1,"name":"pane","image_bounds":{"x":100,"y":100,"width":400,"height":300}}
        {"element_id":"ui_3","parent_id":"ui_2","depth":2,"name":"composer","image_bounds":{"x":120,"y":200,"width":200,"height":40}}
        """;

    [Fact]
    public void FindAt_PicksTheInnermostElement()
    {
        // Three rectangles contain (150, 210); only the smallest is the control the caller meant.
        var hit = ComputerUseElementHitTest.FindAt(Tree, 150, 210);

        Assert.NotNull(hit);
        Assert.Equal("ui_3", hit.Value.ElementId);
    }

    [Fact]
    public void FindAt_FallsBackToTheContainerWhenNoLeafMatches()
    {
        // Inside the pane but outside the composer.
        var hit = ComputerUseElementHitTest.FindAt(Tree, 450, 350);

        Assert.NotNull(hit);
        Assert.Equal("ui_2", hit.Value.ElementId);
    }

    [Fact]
    public void FindAt_ReturnsNullOutsideEveryElement()
    {
        Assert.Null(ComputerUseElementHitTest.FindAt(Tree, 5000, 5000));
    }

    [Fact]
    public void FindAt_ReturnsNullForMissingOrEmptyTree()
    {
        Assert.Null(ComputerUseElementHitTest.FindAt(null, 10, 10));
        Assert.Null(ComputerUseElementHitTest.FindAt(string.Empty, 10, 10));
        Assert.Null(ComputerUseElementHitTest.FindAt("   \n  \n", 10, 10));
    }

    [Fact]
    public void FindAt_IgnoresNodesWithoutImageBounds()
    {
        // `bounds` is in physical desktop pixels and must never be used for an image coordinate:
        // mixing the two is how a click lands somewhere else after a DPI or downscale change.
        const string noImageBounds =
            """
            {"element_id":"ui_9","depth":0,"bounds":{"x":0,"y":0,"width":800,"height":600}}
            """;

        Assert.Null(ComputerUseElementHitTest.FindAt(noImageBounds, 10, 10));
    }

    [Fact]
    public void FindAt_SkipsMalformedLinesInsteadOfThrowing()
    {
        // Recovery path: a partial tree must degrade to "no element" rather than crash the retry.
        const string mixed =
            """
            {"element_id":"ui_bad","depth":0,"image_bounds":{"x":"oops"}}
            not json at all
            {"element_id":"ui_ok","depth":3,"image_bounds":{"x":0,"y":0,"width":50,"height":50}}
            """;

        var hit = ComputerUseElementHitTest.FindAt(mixed, 25, 25);

        Assert.NotNull(hit);
        Assert.Equal("ui_ok", hit.Value.ElementId);
    }

    [Fact]
    public void FindsAt_UsesHalfOpenBounds()
    {
        const string single =
            """
            {"element_id":"ui_1","depth":0,"image_bounds":{"x":10,"y":10,"width":10,"height":10}}
            """;

        Assert.NotNull(ComputerUseElementHitTest.FindAt(single, 10, 10));
        Assert.NotNull(ComputerUseElementHitTest.FindAt(single, 19, 19));
        Assert.Null(ComputerUseElementHitTest.FindAt(single, 20, 19));
        Assert.Null(ComputerUseElementHitTest.FindAt(single, 19, 9));
    }

    [Fact]
    public void FindAt_OnEqualArea_PrefersTheDeeperNode()
    {
        const string nested =
            """
            {"element_id":"ui_shallow","depth":1,"image_bounds":{"x":0,"y":0,"width":10,"height":10}}
            {"element_id":"ui_deep","depth":5,"image_bounds":{"x":0,"y":0,"width":10,"height":10}}
            """;

        Assert.Equal("ui_deep", ComputerUseElementHitTest.FindAt(nested, 5, 5)!.Value.ElementId);
    }
}
