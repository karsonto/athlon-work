using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.CuaProtocol;
using Athlon.Agent.Infrastructure.ComputerUse;

namespace Athlon.Agent.Tests;

/// <summary>
/// Covers the host end of the helper channel: the prepare gate decides whether pointer input lands,
/// submit never gates anything, and a call completes from the matching result line.
/// </summary>
public sealed class CuaHelperChannelTests
{
    private sealed class RecordingObserver(bool approvePrepare) : ICuaHelperObserver
    {
        public List<CuaHelperOperation> Submitted { get; } = [];

        public List<CuaHelperOperation> Preparing { get; } = [];

        public void OnSubmitted(CuaHelperOperation operation) => Submitted.Add(operation);

        public ValueTask<bool> OnPreparingAsync(CuaHelperOperation operation, CancellationToken cancellationToken = default)
        {
            Preparing.Add(operation);
            return ValueTask.FromResult(approvePrepare);
        }
    }

    private static string PrepareLine(string operationId) =>
        CuaHelperProtocol.Event(
            CuaHelperEvents.OperationPrepare,
            operationId,
            waitsForAck: true,
            payload: new { method = CuaHelperMethods.PointerProbe, input = new { kind = "pointer" } });

    [Fact]
    public async Task ApprovedPrepareWritesAnAck()
    {
        var writer = new StringWriter();
        var observer = new RecordingObserver(approvePrepare: true);
        var channel = new CuaHelperChannel(writer, observer);

        await channel.HandleLineAsync(PrepareLine("op-1"));

        Assert.Single(observer.Preparing);
        Assert.Equal("op-1", observer.Preparing[0].OperationId);
        Assert.Contains("\"kind\":\"ack\"", writer.ToString(), StringComparison.Ordinal);
        Assert.Contains("op-1", writer.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefusedPrepareWritesNothingSoThePointerNeverLands()
    {
        var writer = new StringWriter();
        var observer = new RecordingObserver(approvePrepare: false);
        var channel = new CuaHelperChannel(writer, observer);

        await channel.HandleLineAsync(PrepareLine("op-2"));

        Assert.Single(observer.Preparing);
        Assert.Equal(string.Empty, writer.ToString());
    }

    [Fact]
    public async Task SubmitEventIsReportedAndNeverGated()
    {
        var writer = new StringWriter();
        var observer = new RecordingObserver(approvePrepare: false);
        var channel = new CuaHelperChannel(writer, observer);

        await channel.HandleLineAsync(CuaHelperProtocol.Event(
            CuaHelperEvents.OperationSubmit,
            "op-3",
            waitsForAck: false,
            payload: new { method = CuaHelperMethods.PointerProbe, input = "pointer" }));

        Assert.Single(observer.Submitted);
        Assert.Empty(observer.Preparing);
        Assert.Equal(string.Empty, writer.ToString());
    }

    [Fact]
    public async Task CallCompletesFromTheMatchingResultLine()
    {
        var writer = new StringWriter();
        var channel = new CuaHelperChannel(writer, new RecordingObserver(approvePrepare: true));

        var call = channel.CallAsync(CuaHelperMethods.Ping, null, TimeSpan.FromSeconds(5), CancellationToken.None);
        var id = ExtractCallId(writer.ToString());
        await channel.HandleLineAsync(CuaHelperProtocol.Result(id, new { pong = true }));

        var outcome = await call;
        Assert.True(outcome.Success);
        Assert.Contains("pong", outcome.PayloadJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ErrorLineFailsTheCall()
    {
        var writer = new StringWriter();
        var channel = new CuaHelperChannel(writer, new RecordingObserver(approvePrepare: true));

        var call = channel.CallAsync(CuaHelperMethods.ListWindows, null, TimeSpan.FromSeconds(5), CancellationToken.None);
        var id = ExtractCallId(writer.ToString());
        await channel.HandleLineAsync(CuaHelperProtocol.Error(id, "helper.unknown_method", "nope"));

        var outcome = await call;
        Assert.False(outcome.Success);
        Assert.Equal("helper.unknown_method", outcome.ErrorCode);
    }

    private static string ExtractCallId(string writtenLine)
    {
        using var document = System.Text.Json.JsonDocument.Parse(writtenLine.Trim());
        return document.RootElement.GetProperty("id").GetString()!;
    }
}
