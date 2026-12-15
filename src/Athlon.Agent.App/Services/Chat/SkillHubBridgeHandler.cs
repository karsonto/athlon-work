using System.ComponentModel;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Bridges the React SkillHub page to <see cref="SkillHubViewModel"/> via RPC + <c>skillhub</c> statePatch.
/// </summary>
public sealed class SkillHubBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly MainShellViewModel _shell;
    private readonly Dispatcher _dispatcher;

    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;

    public SkillHubBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        MainShellViewModel shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;

        RegisterMethods(_bridge);
        _shell.SkillHubVm.PropertyChanged += OnSkillHubPropertyChanged;
        _shell.SkillHubVm.CatalogChanged += OnCatalogChanged;

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync("skillhub.getState", _ => BuildStateSnapshot());

        bridge.Register("skillhub.refresh", async _ =>
        {
            await _shell.SkillHubVm.RefreshAsync().ConfigureAwait(true);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("skillhub.install", async parameters =>
        {
            var id = GetString(parameters, "id");
            var mode = GetString(parameters, "mode");
            if (string.IsNullOrWhiteSpace(id))
            {
                return new { ok = false, error = "missing id" };
            }

            var result = await _shell.SkillHubVm.InstallByIdAsync(id, mode).ConfigureAwait(true);
            SchedulePushState();
            return result;
        });

        // Kept for older clients: stay on Skill Hub and push the installed list.
        bridge.RegisterSync("skillhub.openInstalled", _ =>
        {
            SchedulePushState();
            return new { ok = true, installedItems = _shell.SkillHubVm.BuildInstalledItems() };
        });

        bridge.Register("skillhub.uninstall", async parameters =>
        {
            var name = GetString(parameters, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                return new { ok = false, error = "missing name" };
            }

            var result = await _shell.SkillHubVm.UninstallLocalAsync(name).ConfigureAwait(true);
            SchedulePushState();
            return result;
        });

        bridge.RegisterSync("skillhub.navigateChat", _ =>
        {
            _shell.CurrentPage = Navigation.AppPage.Chat;
            SchedulePushState();
            return new { ok = true };
        });
    }

    private void OnSkillHubPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SkillHubViewModel.IsLoading)
            or nameof(SkillHubViewModel.LastError))
        {
            SchedulePushState();
        }
    }

    private void OnCatalogChanged(object? sender, EventArgs e) => SchedulePushState();

    public void SchedulePushState()
    {
        if (_disposed || _pushScheduled || !_isReady())
        {
            return;
        }

        _pushScheduled = true;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _pushScheduled = false;
            if (_disposed || !_isReady())
            {
                return;
            }

            var version = Interlocked.Increment(ref _stateVersion);
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch("skillhub", version, BuildStateSnapshot()));
        }));
    }

    public object BuildStateSnapshot() => _shell.SkillHubVm.BuildStateSnapshot();

    private static string? GetString(JsonElement? parameters, string name)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el))
        {
            return el.ValueKind switch
            {
                JsonValueKind.String => el.GetString(),
                JsonValueKind.Number => el.GetRawText(),
                _ => el.ToString()
            };
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _shell.SkillHubVm.PropertyChanged -= OnSkillHubPropertyChanged;
        _shell.SkillHubVm.CatalogChanged -= OnCatalogChanged;
    }
}
