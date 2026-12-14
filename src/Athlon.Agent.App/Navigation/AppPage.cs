namespace Athlon.Agent.App.Navigation;

public enum AppPage
{
    Chat,
    Settings,
    Knowledge,
    SkillHub,
    Teams
}

public static class AppPageExtensions
{
    public static AppPage Parse(string? page) =>
        page?.Trim() switch
        {
            nameof(AppPage.Settings) => AppPage.Settings,
            nameof(AppPage.Knowledge) => AppPage.Knowledge,
            nameof(AppPage.SkillHub) => AppPage.SkillHub,
            nameof(AppPage.Teams) => AppPage.Teams,
            // Legacy settings / deep-links that still say "Schedule" land on Chat.
            "Schedule" => AppPage.Chat,
            _ => AppPage.Chat
        };

    public static string ToPageKey(this AppPage page) => page.ToString();
}
