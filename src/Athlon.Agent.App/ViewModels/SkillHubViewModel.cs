using System.Text.Json;
using Athlon.Agent.App.Localization;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure;
using Athlon.Agent.Infrastructure.Prompt;
using Athlon.Agent.Infrastructure.SkillHub;
using Athlon.Agent.Skills;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.ViewModels;

public sealed partial class SkillHubViewModel : ObservableObject
{
    private readonly ISkillHubClient _client;
    private readonly SkillPackageInstaller _installer;
    private readonly IAgentSkillCatalog _catalog;
    private readonly IAppPathProvider _paths;
    private readonly AppSettings _settings;
    private readonly ILocalizationService _localization;
    private readonly IUserNotifier _notifier;
    private Action _onSkillsInstalled = () => { };
    private IReadOnlyList<RemoteSkillDto> _items = [];
    private IReadOnlyList<object> _wireItems = [];
    private string? _emptyMessage;
    private string? _catalogError;

    public SkillHubViewModel(
        ISkillHubClient client,
        SkillPackageInstaller installer,
        IAgentSkillCatalog catalog,
        IAppPathProvider paths,
        AppSettings settings,
        ILocalizationService localization,
        IUserNotifier notifier)
    {
        _client = client;
        _installer = installer;
        _catalog = catalog;
        _paths = paths;
        _settings = settings;
        _localization = localization;
        _notifier = notifier;
    }

    public void Configure(Action onSkillsInstalled)
    {
        _onSkillsInstalled = onSkillsInstalled;
    }

    /// <summary>Raised when catalog wire items change (for React statePatch).</summary>
    public event EventHandler? CatalogChanged;

    [ObservableProperty]
    private bool isLoading;

    [ObservableProperty]
    private string? lastError;

    public object BuildStateSnapshot() => new
    {
        isLoading = IsLoading,
        error = _catalogError ?? LastError,
        emptyMessage = _emptyMessage ?? _localization["SkillHub_Empty"],
        items = _wireItems,
        installedItems = BuildInstalledItems(),
    };

    public IReadOnlyList<object> BuildInstalledItems()
    {
        try
        {
            _catalog.Reload();
        }
        catch (Exception ex)
        {
            App.StartupTrace($"SkillHub installed list reload failed: {ex.Message}");
        }

        return _catalog.Skills
            .OrderBy(skill => skill.Name, StringComparer.OrdinalIgnoreCase)
            .Select(skill => (object)new
            {
                name = skill.Name,
                description = skill.Description,
                directoryPath = skill.SkillDirectory ?? string.Empty,
                enabled = SkillFilter.IsEnabled(skill, _settings)
            })
            .ToArray();
    }

    public async Task<object> UninstallLocalAsync(
        string skillName,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(skillName))
        {
            return new { ok = false, error = "missing name" };
        }

        try
        {
            await _installer.UninstallLocalAsync(skillName.Trim(), cancellationToken).ConfigureAwait(true);
            try
            {
                _onSkillsInstalled();
            }
            catch (Exception ex)
            {
                App.StartupTrace($"SkillHub post-uninstall refresh failed: {ex.Message}");
            }

            _notifier.InfoText(
                "SkillHub_Title",
                _localization.Format("SkillHub_UninstallSuccess", skillName.Trim()));

            if (_client.IsConfigured && _items.Count > 0)
            {
                var availability = await ClassifyAllAsync(cancellationToken).ConfigureAwait(true);
                EmitCatalog(availability);
            }

            CatalogChanged?.Invoke(this, EventArgs.Empty);
            return new { ok = true, name = skillName.Trim() };
        }
        catch (Exception ex)
        {
            _notifier.WarningText("SkillHub_Title", ex.Message);
            return new { ok = false, name = skillName.Trim(), error = ex.Message };
        }
    }

    public async Task RefreshAsync(CancellationToken cancellationToken = default)
    {
        IsLoading = true;
        LastError = null;
        try
        {
            if (!_client.IsConfigured)
            {
                EmitCatalogError(_localization["SkillHub_NoServer"]);
                return;
            }

            _items = await _client.ListAsync(cancellationToken).ConfigureAwait(true);
            var availability = await ClassifyAllAsync(cancellationToken).ConfigureAwait(true);
            EmitCatalog(availability);
        }
        catch (Exception ex)
        {
            LastError = ex.Message;
            EmitCatalogError(ex.Message);
        }
        finally
        {
            IsLoading = false;
            CatalogChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    public async Task<object> InstallByIdAsync(
        string skillId,
        string? mode,
        CancellationToken cancellationToken = default)
    {
        var fullDownload = !string.Equals(mode, SkillInstallClassifier.Update, StringComparison.OrdinalIgnoreCase);
        var skill = _items.FirstOrDefault(item =>
            string.Equals(item.Id, skillId, StringComparison.Ordinal)
            || string.Equals(item.EnglishName, skillId, StringComparison.OrdinalIgnoreCase));
        if (skill is null)
        {
            var notFound = _localization["SkillHub_SkillNotFound"];
            _notifier.WarningText("SkillHub_Title", notFound);
            return new { ok = false, id = skillId, error = notFound };
        }

        try
        {
            await _installer.InstallAsync(skill, fullDownload, cancellationToken).ConfigureAwait(true);
            _catalog.Reload();
            _notifier.InfoText("SkillHub_Title", _localization.Format("SkillHub_InstallSuccess", skill.Name));
            try
            {
                _onSkillsInstalled();
            }
            catch (Exception ex)
            {
                App.StartupTrace($"SkillHub post-install refresh failed: {ex.Message}");
            }

            var availability = await ClassifyAllAsync(cancellationToken).ConfigureAwait(true);
            EmitCatalog(availability);
            CatalogChanged?.Invoke(this, EventArgs.Empty);

            return new
            {
                ok = true,
                id = skillId,
                englishName = skill.EnglishName,
                name = skill.Name
            };
        }
        catch (Exception ex)
        {
            _notifier.WarningText("SkillHub_Title", ex.Message);
            return new
            {
                ok = false,
                id = skillId,
                error = ex.Message,
                englishName = skill.EnglishName,
                name = skill.Name
            };
        }
    }

    /// <summary>Unwraps a WebView2 message that may be a JSON string literal wrapping an object.</summary>
    public static string UnwrapWebMessageJson(string webMessageAsJson)
    {
        if (string.IsNullOrWhiteSpace(webMessageAsJson))
        {
            return webMessageAsJson;
        }

        try
        {
            using var doc = JsonDocument.Parse(webMessageAsJson);
            if (doc.RootElement.ValueKind == JsonValueKind.String)
            {
                return doc.RootElement.GetString() ?? webMessageAsJson;
            }
        }
        catch (JsonException)
        {
            // return raw
        }

        return webMessageAsJson;
    }

    public static string? ReadWireId(JsonElement root)
    {
        if (!root.TryGetProperty("id", out var idEl))
        {
            return null;
        }

        return idEl.ValueKind switch
        {
            JsonValueKind.String => idEl.GetString(),
            JsonValueKind.Number => idEl.GetRawText(),
            JsonValueKind.True or JsonValueKind.False => idEl.GetRawText(),
            _ => idEl.ToString()
        };
    }

    private async Task<IReadOnlyDictionary<string, string>> ClassifyAllAsync(CancellationToken cancellationToken)
    {
        var availability = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in _items)
        {
            availability[item.Id] = await ClassifyAsync(item, cancellationToken).ConfigureAwait(true);
        }

        return availability;
    }

    private async Task<string> ClassifyAsync(RemoteSkillDto item, CancellationToken cancellationToken)
    {
        var directory = SkillInstallClassifier.FindInstalledDirectory(_paths.SkillsPath, item);
        if (directory is null)
        {
            return SkillInstallClassifier.Use;
        }

        try
        {
            var manifestText = (await _client.GetManifestAsync(item.Id, cancellationToken).ConfigureAwait(true))
                .TrimEnd('\r', '\n');
            var anchorId = SkillManifest.TryParse(manifestText, out var manifest) && manifest is not null
                ? manifest.SkillId
                : item.Id;
            var anchor = SkillAnchorStore.Get(_paths.SkillAnchorsPath, anchorId);
            return SkillInstallClassifier.Classify(directory, manifestText, anchor);
        }
        catch (Exception)
        {
            return SkillInstallClassifier.Installed;
        }
    }

    private void EmitCatalog(IReadOnlyDictionary<string, string> availability)
    {
        _catalogError = null;
        _emptyMessage = _localization["SkillHub_Empty"];
        _wireItems = _items
            .Select(item => ToWireItem(
                item,
                availability.TryGetValue(item.Id, out var action) ? action : SkillInstallClassifier.Use))
            .ToArray();
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private void EmitCatalogError(string error)
    {
        _catalogError = error;
        _wireItems = [];
        CatalogChanged?.Invoke(this, EventArgs.Empty);
    }

    private static object ToWireItem(RemoteSkillDto item, string availability) =>
        new
        {
            id = item.Id,
            englishName = item.EnglishName,
            name = item.Name,
            description = item.Description,
            category = item.Category,
            position = item.Position,
            packageSize = item.PackageSize,
            packageSha256 = item.PackageSha256,
            commitSeq = item.CommitSeq,
            download = item.Download,
            availability,
            installed = string.Equals(availability, SkillInstallClassifier.Installed, StringComparison.Ordinal)
        };

    [RelayCommand]
    private Task RefreshCommand() => RefreshAsync();
}
