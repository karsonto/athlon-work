using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Core.Storage;

namespace Athlon.Agent.Infrastructure.Storage.Repositories;

public sealed class AppSettingsFileRepository(IAppPathProvider paths, IJsonFileStore jsonFileStore) : IAppSettingsRepository
{
    public async Task SaveSettingsAsync(AppSettings settings, CancellationToken cancellationToken = default)
    {
        settings.Model.LegacyApiKeyCredentialName = null;
        Directory.CreateDirectory(paths.ConfigPath);
        await jsonFileStore.SaveAsync(Path.Combine(paths.ConfigPath, "settings.json"), settings, cancellationToken);
    }

    public async Task<AppSettings> LoadSettingsAsync(CancellationToken cancellationToken = default)
    {
        paths.EnsureCreated();
        var path = Path.Combine(paths.ConfigPath, "settings.json");
        var settings = await jsonFileStore.LoadAsync<AppSettings>(path, cancellationToken);
        if (settings is null)
        {
            var defaults = CreateDefaultSettings();
            await SaveSettingsAsync(defaults, cancellationToken);
            return defaults;
        }

        if (RemoveLegacyMyDocumentsWorkspace(settings))
        {
            await SaveSettingsAsync(settings, cancellationToken);
        }

        if (MigrateComputerUsePerformance(settings))
        {
            await SaveSettingsAsync(settings, cancellationToken);
        }

        return settings;
    }

    private static AppSettings CreateDefaultSettings() => new();

    /// <summary>
    /// Moves computer use onto the faster capture profile exactly once.
    ///
    /// Every Computer Use tunable is persisted, so changing the defaults alone left existing
    /// installations on the old (slow) numbers forever: a 1600px / quality-80 screenshot of a
    /// 1353x915 window, and four 75ms stability samples after every click. Values that still equal
    /// the old shipped defaults are the ones nobody chose, so only those are rewritten; a value the
    /// user actually picked is kept and just stamped.
    /// </summary>
    private static bool MigrateComputerUsePerformance(AppSettings settings)
    {
        var computerUse = settings.ComputerUse;
        if (computerUse.PerformanceProfileVersion >= ComputerUsePerformanceProfile.CurrentVersion)
        {
            return false;
        }

        if (computerUse.ScreenshotMaxLongestEdge == 1600)
        {
            computerUse.ScreenshotMaxLongestEdge = 1024;
        }

        if (computerUse.ScreenshotJpegQuality == 80)
        {
            computerUse.ScreenshotJpegQuality = 70;
        }

        if (computerUse.SettleSampleIntervalMs == 75)
        {
            computerUse.SettleSampleIntervalMs = 50;
        }

        if (computerUse.SettleMinimumSamples == 4)
        {
            computerUse.SettleMinimumSamples = 2;
        }

        computerUse.PerformanceProfileVersion = ComputerUsePerformanceProfile.CurrentVersion;
        return true;
    }

    private static bool RemoveLegacyMyDocumentsWorkspace(AppSettings settings)
    {
        var myDocuments = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        var removed = settings.Workspaces.RemoveAll(workspace =>
            !string.IsNullOrWhiteSpace(workspace.RootPath)
            &&
            string.Equals(Path.GetFullPath(workspace.RootPath), Path.GetFullPath(myDocuments), StringComparison.OrdinalIgnoreCase));

        return removed > 0;
    }
}
