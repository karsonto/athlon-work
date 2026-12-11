using System.Text.Json;
using Athlon.Agent.App.Services.Chat;
using Xunit;

namespace Athlon.Agent.Tests;

public sealed class ComposerBridgeHandlerTests
{
    [Fact]
    public async Task WebBridgeDispatcher_routes_sync_and_async_rpc_requests()
    {
        var dispatcher = new WebBridgeDispatcher();
        dispatcher.RegisterSync("echo", p => new { value = p?.GetProperty("text").GetString() });
        dispatcher.Register("asyncAdd", async p =>
        {
            await Task.Yield();
            var a = p?.GetProperty("a").GetInt32() ?? 0;
            var b = p?.GetProperty("b").GetInt32() ?? 0;
            return new { sum = a + b };
        });

        using var echoParams = JsonDocument.Parse("""{"text":"hello"}""");
        var echoJson = await dispatcher.DispatchAsync("rpc-1", "echo", echoParams.RootElement);
        using var echoDoc = JsonDocument.Parse(echoJson);
        Assert.Equal("rpcResponse", echoDoc.RootElement.GetProperty("command").GetString());
        Assert.Equal("rpc-1", echoDoc.RootElement.GetProperty("id").GetString());
        Assert.True(echoDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("hello", echoDoc.RootElement.GetProperty("result").GetProperty("value").GetString());

        using var addParams = JsonDocument.Parse("""{"a":12,"b":30}""");
        var addJson = await dispatcher.DispatchAsync("rpc-2", "asyncAdd", addParams.RootElement);
        using var addDoc = JsonDocument.Parse(addJson);
        Assert.True(addDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal(42, addDoc.RootElement.GetProperty("result").GetProperty("sum").GetInt32());
    }

    [Fact]
    public async Task WebBridgeDispatcher_returns_structured_error_for_unknown_method_or_exception()
    {
        var dispatcher = new WebBridgeDispatcher();
        dispatcher.RegisterSync("boom", _ => throw new InvalidOperationException("bad input"));

        var missingJson = await dispatcher.DispatchAsync("rpc-3", "nope", null);
        using var missingDoc = JsonDocument.Parse(missingJson);
        Assert.False(missingDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Contains("Unknown IPC method", missingDoc.RootElement.GetProperty("error").GetString());

        var boomJson = await dispatcher.DispatchAsync("rpc-4", "boom", null);
        using var boomDoc = JsonDocument.Parse(boomJson);
        Assert.False(boomDoc.RootElement.GetProperty("ok").GetBoolean());
        Assert.Equal("bad input", boomDoc.RootElement.GetProperty("error").GetString());
    }

    [Fact]
    public void WebBridgeDispatcher_serializes_statePatch_and_hostEvent_envelopes()
    {
        var patchJson = WebBridgeDispatcher.SerializeStatePatch("composer", 7, new { enabled = true });
        using var patchDoc = JsonDocument.Parse(patchJson);
        Assert.Equal("statePatch", patchDoc.RootElement.GetProperty("command").GetString());
        Assert.Equal("composer", patchDoc.RootElement.GetProperty("topic").GetString());
        Assert.Equal(7, patchDoc.RootElement.GetProperty("version").GetInt64());
        Assert.True(patchDoc.RootElement.GetProperty("state").GetProperty("enabled").GetBoolean());

        var eventJson = WebBridgeDispatcher.SerializeHostEvent("composer.focus");
        using var eventDoc = JsonDocument.Parse(eventJson);
        Assert.Equal("hostEvent", eventDoc.RootElement.GetProperty("command").GetString());
        Assert.Equal("composer.focus", eventDoc.RootElement.GetProperty("event").GetString());
    }
}
