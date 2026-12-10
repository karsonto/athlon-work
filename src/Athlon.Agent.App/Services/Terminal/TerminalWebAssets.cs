using System.IO;

namespace Athlon.Agent.App.Services.Terminal;

internal static class TerminalWebAssets
{
    public const string VirtualHost = "athlon.terminal.assets";

    public static string VirtualBaseUrl => $"https://{VirtualHost}/";

    public static string AssetsDirectory =>
        Path.Combine(AppContext.BaseDirectory, "Assets", "Terminal");

    public static string IndexUrl => $"{VirtualBaseUrl}index.html";
}
