namespace Athlon.Agent.Core;

public enum WorkspaceKind
{
    Local = 0,
    Ssh = 1,
    /// <summary>Container-native Unix paths (e.g. cloud sandbox <c>/workspace</c>).</summary>
    Container = 2
}

public static class WorkspaceKinds
{
    public const string Local = "local";
    public const string Ssh = "ssh";
    public const string Container = "container";

    public static WorkspaceKind Parse(string? value)
    {
        if (string.Equals(value, Ssh, StringComparison.OrdinalIgnoreCase))
        {
            return WorkspaceKind.Ssh;
        }

        if (string.Equals(value, Container, StringComparison.OrdinalIgnoreCase))
        {
            return WorkspaceKind.Container;
        }

        return WorkspaceKind.Local;
    }

    public static string ToSettingsValue(WorkspaceKind kind) =>
        kind switch
        {
            WorkspaceKind.Ssh => Ssh,
            WorkspaceKind.Container => Container,
            _ => Local
        };

    public static bool UsesUnixPaths(WorkspaceKind kind) =>
        kind is WorkspaceKind.Ssh or WorkspaceKind.Container;
}
