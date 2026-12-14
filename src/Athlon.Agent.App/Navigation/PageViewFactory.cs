using System.Windows;
using System.Windows.Controls;
using Athlon.Agent.App.Views;

namespace Athlon.Agent.App.Navigation;

public sealed class PageViewFactory
{
    private readonly Dictionary<AppPage, Lazy<UserControl>> _pages = new();

    public UserControl GetOrCreate(AppPage page)
    {
        if (!_pages.TryGetValue(page, out var lazy))
        {
            lazy = new Lazy<UserControl>(() => CreateView(page));
            _pages[page] = lazy;
        }

        return lazy.Value;
    }

    public void Preload(AppPage page) => _ = GetOrCreate(page);

    private static UserControl CreateView(AppPage page) =>
        page switch
        {
            // Chat and all migrated pages render inside UnifiedShellWebView (React).
            // Keep a lightweight placeholder so CurrentPageView binding stays non-null
            // if PageHost is briefly visible during transitions.
            AppPage.Chat => new ChatPageView(),
            AppPage.Settings => CreateReactHostedPlaceholder("Settings"),
            AppPage.Knowledge => CreateReactHostedPlaceholder("Knowledge"),
            AppPage.SkillHub => CreateReactHostedPlaceholder("SkillHub"),
            AppPage.Teams => CreateReactHostedPlaceholder("Teams"),
            _ => new ChatPageView()
        };

    private static UserControl CreateReactHostedPlaceholder(string pageName) =>
        new()
        {
            Content = new TextBlock
            {
                Text = pageName,
                Visibility = Visibility.Collapsed
            }
        };
}
