using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Services;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>Composer-topic RPC for editing or regenerating a prior turn.</summary>
public sealed class ChatRewriteBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly ChatTurnRewriteService _rewrite;
    private readonly Action? _afterRewrite;
    private bool _disposed;

    public ChatRewriteBridgeHandler(
        WebBridgeDispatcher bridge,
        ChatTurnRewriteService rewrite,
        Dispatcher dispatcher,
        Action? afterRewrite = null)
    {
        _ = dispatcher;
        _bridge = bridge;
        _rewrite = rewrite;
        _afterRewrite = afterRewrite;
        _bridge.Register(WebBridgeMethods.Composer.EditMessage, OnEditAsync);
        _bridge.Register(WebBridgeMethods.Composer.Regenerate, OnRegenerateAsync);
    }

    private async Task<object?> OnEditAsync(JsonElement? parameters)
    {
        await _rewrite.EditAsync(JsonElementParams.GetString(parameters, "messageId")).ConfigureAwait(true);
        _afterRewrite?.Invoke();
        return new { ok = true };
    }

    private async Task<object?> OnRegenerateAsync(JsonElement? parameters)
    {
        await _rewrite.RegenerateAsync(JsonElementParams.GetString(parameters, "messageId")).ConfigureAwait(true);
        _afterRewrite?.Invoke();
        return new { ok = true };
    }

    public void Dispose()
    {
        _disposed = true;
        _ = _disposed;
    }
}
