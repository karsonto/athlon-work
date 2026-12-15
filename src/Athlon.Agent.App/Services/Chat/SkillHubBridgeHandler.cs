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
    private readonly MainShellViewModel _shell;
    private readonly BridgeStatePusher _pusher;
    private bool _disposed;

    public SkillHubBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        MainShellViewModel shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _shell = shell;
        _pusher = new BridgeStatePusher(
            "skillhub",
            postJson,
            isReady,
            BuildStateSnapshot,
            dispatcher);

        RegisterMethods(_bridge);
        _shell.SkillHubVm.PropertyChanged += OnSkillHubPropertyChanged;
        _shell.SkillHubVm.CatalogChanged += OnCatalogChanged;

        if (isReady())
        {
            _pusher.Schedule();
        }
    }

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync("skillhub.getState", _ => BuildStateSnapshot());

        bridge.Register("skillhub.refresh", async _ =>
        {
            await _shell.SkillHubVm.RefreshAsync().ConfigureAwait(true);
            _pusher.Schedule();
            return new { ok = true };
        });

        bridge.Register("skillhub.install", async parameters =>
        {
            var id = JsonElementParams.GetString(parameters, "id");
            var mode = JsonElementParams.GetString(parameters, "mode");
            if (string.IsNullOrWhiteSpace(id))
            {
                return new { ok = false, error = "missing id" };
            }

            var result = await _shell.SkillHubVm.InstallByIdAsync(id, mode).ConfigureAwait(true);
            _pusher.Schedule();
            return result;
        });

        // Kept for older clients: stay on Skill Hub and push the installed list.
        bridge.RegisterSync("skillhub.openInstalled", _ =>
        {
            _pusher.Schedule();
            return new { ok = true, installedItems = _shell.SkillHubVm.BuildInstalledItems() };
        });

        bridge.Register("skillhub.uninstall", async parameters =>
        {
            var name = JsonElementParams.GetString(parameters, "name");
            if (string.IsNullOrWhiteSpace(name))
            {
                return new { ok = false, error = "missing name" };
            }

            var result = await _shell.SkillHubVm.UninstallLocalAsync(name).ConfigureAwait(true);
            _pusher.Schedule();
            return result;
        });

        bridge.RegisterSync("skillhub.navigateChat", _ =>
        {
            _shell.CurrentPage = Navigation.AppPage.Chat;
            _pusher.Schedule();
            return new { ok = true };
        });
    }

    private void OnSkillHubPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SkillHubViewModel.IsLoading)
            or nameof(SkillHubViewModel.LastError))
        {
            _pusher.Schedule();
        }
    }

    private void OnCatalogChanged(object? sender, EventArgs e) => _pusher.Schedule();

    public void SchedulePushState() => _pusher.Schedule();

    public object BuildStateSnapshot() => _shell.SkillHubVm.BuildStateSnapshot();

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _pusher.Dispose();
        _shell.SkillHubVm.PropertyChanged -= OnSkillHubPropertyChanged;
        _shell.SkillHubVm.CatalogChanged -= OnCatalogChanged;
    }
}
