using Athlon.Agent.Core.ComputerUse;

namespace Athlon.Agent.Tests;

public sealed class ComputerUseDriftRiskReuseTests
{
    private static readonly ComputerUseElementIdentity Button = new(
        "Button",
        "Save",
        10,
        20,
        80,
        24,
        true);

    [Fact]
    public void Drift_AcceptsTheSameControl()
    {
        // The value of a text field is not part of the identity, so an identical label and bounds
        // stay the same target after typing.
        Assert.Null(ComputerUseElementDrift.Changed(Button, Button));
    }

    [Fact]
    public void Drift_RejectsAMovedOrRenamedControl()
    {
        Assert.Equal("element gone", ComputerUseElementDrift.Changed(Button, null));
        Assert.Equal(
            "role changed",
            ComputerUseElementDrift.Changed(Button, Button with { Role = "Edit" }));
        Assert.Equal(
            "label changed",
            ComputerUseElementDrift.Changed(Button, Button with { Name = "Send" }));
        Assert.Equal(
            "frame changed",
            ComputerUseElementDrift.Changed(Button, Button with { X = Button.X + 2 }));
        Assert.Equal(
            "frame unknown",
            ComputerUseElementDrift.Changed(Button, Button with { HasBounds = false }));
    }

    [Fact]
    public void Drift_IndexesNameRoleAndBoundsFromTheTree()
    {
        const string tree = """
            [
              {"element_id":"ui_1","name":"Send","control_type":"Button","bounds":{"x":1,"y":2,"width":3,"height":4}},
              {"element_id":"ui_2","name":"Note","control_type":"Edit"}
            ]
            """;

        var indexed = ComputerUseElementDrift.Index(tree);
        Assert.Equal("Button", indexed["ui_1"].Role);
        Assert.Equal("Send", indexed["ui_1"].Name);
        Assert.True(indexed["ui_1"].HasBounds);
        Assert.False(indexed["ui_2"].HasBounds);
        Assert.Empty(ComputerUseElementDrift.Index("not-json"));
    }

    [Fact]
    public void Risk_ClassifiesIrreversibleLabelsAndDeleteKeysOnly()
    {
        Assert.Equal(ComputerUseRiskClass.Send, ComputerUseActionRisk.Classify("click", "Send", null));
        Assert.Equal(ComputerUseRiskClass.Send, ComputerUseActionRisk.Classify("invoke", "发送", null));
        Assert.Equal(ComputerUseRiskClass.Delete, ComputerUseActionRisk.Classify("click", "Delete", null));
        Assert.Equal(ComputerUseRiskClass.Delete, ComputerUseActionRisk.Classify("hotkey", "Editor", "CTRL+DELETE"));
        Assert.Equal(ComputerUseRiskClass.Purchase, ComputerUseActionRisk.Classify("click", "Pay now", null));
        Assert.Equal(
            ComputerUseRiskClass.Credential,
            ComputerUseActionRisk.Classify("set_value", "Password", null));

        // Typing the word "delete" into an ordinary field is not a delete action.
        Assert.Equal(ComputerUseRiskClass.None, ComputerUseActionRisk.Classify("type_text", "Body", null));
        Assert.Equal(ComputerUseRiskClass.None, ComputerUseActionRisk.Classify("click", "Save", null));
        Assert.Equal(ComputerUseRiskClass.None, ComputerUseActionRisk.Classify("getState", "Send", null));
        // A click on a password field does not type a secret.
        Assert.Equal(ComputerUseRiskClass.None, ComputerUseActionRisk.Classify("click", "Password", null));
    }

    [Fact]
    public void FrameReuse_RequiresTheSameSignatureInsideTheWindow()
    {
        var at = DateTimeOffset.Parse("2026-12-21T12:00:00Z");
        Assert.True(ComputerUseFrameReuse.ShouldReuse(5, 5, at, at.AddSeconds(30)));
        Assert.False(ComputerUseFrameReuse.ShouldReuse(5, 6, at, at.AddSeconds(1)));
        Assert.False(ComputerUseFrameReuse.ShouldReuse(5, 5, at, at.AddSeconds(31)));
        Assert.False(ComputerUseFrameReuse.ShouldReuse(null, 5, at, at));
    }

    [Fact]
    public void FrameReuse_MatchesCursorObservesAndWindowHandles()
    {
        Assert.True(ComputerUseFrameReuse.SameTarget(null, 0, null));
        var window = new ComputerUseObserveTarget(WindowHandle: 42, WindowTitle: "Notepad");
        Assert.True(ComputerUseFrameReuse.SameTarget(window, 42, new ComputerUseObserveTarget(WindowHandle: 42)));
        Assert.False(ComputerUseFrameReuse.SameTarget(window, 42, null));
        Assert.False(ComputerUseFrameReuse.SameTarget(
            window,
            42,
            new ComputerUseObserveTarget(WindowHandle: 7)));
    }
}
