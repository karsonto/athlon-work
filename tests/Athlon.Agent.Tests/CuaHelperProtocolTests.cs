using Athlon.Agent.CuaProtocol;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the helper wire contract: one compact JSON object per line, and the prepare event that
/// makes pointer input wait for the host's acknowledgement.
/// </summary>
public sealed class CuaHelperProtocolTests
{
    [Fact]
    public void CallRoundTripsIdAndMethod()
    {
        var line = CuaHelperProtocol.Call("c-1", CuaHelperMethods.Ping, new { value = 3 });

        Assert.True(CuaHelperProtocol.TryParse(line, out var inbound));
        Assert.Equal(CuaHelperKinds.Call, inbound.Kind);
        Assert.Equal("c-1", inbound.Id);
        Assert.Equal(CuaHelperMethods.Ping, inbound.Method);
        Assert.Equal(3, inbound.Params.GetProperty("value").GetInt32());
    }

    [Fact]
    public void AckCarriesOnlyTheOperationId()
    {
        var line = CuaHelperProtocol.Ack("op-7");

        Assert.True(CuaHelperProtocol.TryParse(line, out var inbound));
        Assert.Equal(CuaHelperKinds.Ack, inbound.Kind);
        Assert.Equal("op-7", inbound.OperationId);
        Assert.Null(inbound.Id);
    }

    [Fact]
    public void PrepareEventSignalsThatItWaitsForAck()
    {
        var line = CuaHelperProtocol.Event(
            CuaHelperEvents.OperationPrepare,
            "op-1",
            waitsForAck: true,
            payload: new { kind = "pointer" });

        using var document = System.Text.Json.JsonDocument.Parse(line);
        var root = document.RootElement;
        Assert.Equal(CuaHelperKinds.Event, root.GetProperty("kind").GetString());
        Assert.Equal(CuaHelperEvents.OperationPrepare, root.GetProperty("event").GetString());
        Assert.Equal("op-1", root.GetProperty("operationId").GetString());
        Assert.True(root.GetProperty("waitsForAck").GetBoolean());
        Assert.DoesNotContain('\n', line);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not json")]
    [InlineData("{\"id\":\"1\"}")]
    [InlineData("[]")]
    public void MalformedLinesAreRejectedWithoutThrowing(string line)
    {
        Assert.False(CuaHelperProtocol.TryParse(line, out _));
    }

    [Fact]
    public void ErrorLineReportsCodeAndMessage()
    {
        var line = CuaHelperProtocol.Error("c-2", "helper.unknown_method", "nope");

        Assert.True(CuaHelperProtocol.TryParse(line, out var inbound));
        Assert.Equal(CuaHelperKinds.Error, inbound.Kind);
        Assert.Equal("c-2", inbound.Id);
        Assert.Contains("helper.unknown_method", line, StringComparison.Ordinal);
    }
}
