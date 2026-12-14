namespace Athlon.Agent.App.Navigation;

/// <summary>
/// Pages whose content is rendered inside the unified React shell WebView
/// (chat geometry). Pages not listed keep <c>sidebarOnly</c> + WPF <c>PageHost</c>.
/// Expand this set as each native page migrates.
/// </summary>
public static class ReactHostedPages
{
    private static readonly HashSet<AppPage> Hosted = new()
    {
        AppPage.Chat,
        AppPage.SkillHub,
        AppPage.Settings,
        AppPage.Knowledge,
        AppPage.Teams,
    };

    public static bool Contains(AppPage page) => Hosted.Contains(page);

    public static void Add(AppPage page) => Hosted.Add(page);

    /// <summary>Test/reset helper — replaces the hosted set (always includes Chat).</summary>
    internal static void ResetForTests(params AppPage[] pages)
    {
        Hosted.Clear();
        Hosted.Add(AppPage.Chat);
        foreach (var page in pages)
        {
            Hosted.Add(page);
        }
    }
}
