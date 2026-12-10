using System.IO;
using System.Windows.Media;
using Athlon.Agent.App.Services.Terminal;
using Athlon.Agent.App.Services.Terminal.Pty;
using Athlon.Agent.App.Themes;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Core;
using Athlon.Agent.Infrastructure.Ssh;

namespace Athlon.Agent.App.Services;

/// <summary>Resolves shell, cwd, and theme for right-pane interactive terminals.</summary>
internal static class WorkspaceTerminalBootstrap
{
    public const string ShellCmd = "cmd";
    public const string ShellPowerShell = "powershell";
    public const string ShellPwsh = "pwsh";
    public const string BridgeFileName = "Athlon.Agent.SshPtyBridge.exe";

    // Campbell palette (COLORREF / BGR byte order), matching Windows Terminal defaults.
    public static readonly uint[] CampbellColorTable =
    [
        0x0C0C0C, 0xC50F1F, 0x13A10E, 0xC19C00,
        0x0037DA, 0x881391, 0x3A96DD, 0xCCCCCC,
        0x767676, 0xE74856, 0x16C60C, 0xF9F1A5,
        0x3B78FF, 0xB4009E, 0x61D6D6, 0xF2F2F2
    ];

    public static string NormalizeShellPreference(string? preferredShell)
    {
        if (string.Equals(preferredShell, ShellPwsh, StringComparison.OrdinalIgnoreCase))
        {
            return ShellPwsh;
        }

        if (string.Equals(preferredShell, ShellPowerShell, StringComparison.OrdinalIgnoreCase)
            || string.Equals(preferredShell, "WindowsPowerShell", StringComparison.OrdinalIgnoreCase))
        {
            return ShellPowerShell;
        }

        return ShellCmd;
    }

    public static string ResolveStartupCommandLine(string? preferredShell = null)
    {
        var preference = NormalizeShellPreference(preferredShell);
        string[] order = preference switch
        {
            ShellPwsh => ["pwsh.exe", "powershell.exe", "cmd.exe"],
            ShellPowerShell => ["powershell.exe", "pwsh.exe", "cmd.exe"],
            _ => ["cmd.exe", "powershell.exe", "pwsh.exe"]
        };

        foreach (var candidate in order)
        {
            if (ExecutableExists(candidate))
            {
                return candidate;
            }
        }

        return "cmd.exe";
    }

    public static string? ResolveWorkingDirectory(IActiveWorkspaceContext? workspace)
    {
        if (workspace?.Kind == WorkspaceKind.Local
            && !string.IsNullOrWhiteSpace(workspace.RootPath)
            && Directory.Exists(workspace.RootPath))
        {
            return Path.GetFullPath(workspace.RootPath);
        }

        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return Directory.Exists(profile) ? profile : null;
    }

    public static string BridgeExecutablePath =>
        Path.Combine(AppContext.BaseDirectory, BridgeFileName);

    public static async Task<TerminalLaunch> PrepareAsync(
        AppSettings settings,
        IActiveWorkspaceContext workspace,
        SshWorkspaceConnectionService ssh,
        CancellationToken cancellationToken = default)
    {
        if (workspace.Kind != WorkspaceKind.Ssh)
        {
            return PrepareLocal(settings, workspace);
        }

        try
        {
            return await PrepareRemoteAsync(settings, workspace, ssh, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return new TerminalLaunch
            {
                IsRemote = true,
                WorkingDirectory = workspace.RootPath,
                RemoteHost = string.IsNullOrWhiteSpace(workspace.DisplayName) ? null : workspace.DisplayName,
                StartupError = ex.Message
            };
        }
    }

    public static void Apply(TerminalWorkspaceTabViewModel tab, TerminalLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(tab);
        ArgumentNullException.ThrowIfNull(launch);
        var previous = tab.Handshake;
        tab.Handshake = launch.Handshake;
        if (!ReferenceEquals(previous, launch.Handshake))
        {
            previous?.Dispose();
        }

        tab.StartupCommandLine = launch.StartupCommandLine;
        tab.WorkingDirectory = launch.WorkingDirectory;
        tab.Caption = launch.Caption;
        tab.IsRemote = launch.IsRemote;
        tab.StartupError = launch.StartupError;
    }

    private static TerminalLaunch PrepareLocal(AppSettings settings, IActiveWorkspaceContext workspace)
    {
        var command = ResolveStartupCommandLine(settings.Ui.TerminalShell);
        var cwd = ResolveWorkingDirectory(workspace);
        return new TerminalLaunch
        {
            StartupCommandLine = command,
            WorkingDirectory = cwd,
            IsRemote = false
        };
    }

    private static async Task<TerminalLaunch> PrepareRemoteAsync(
        AppSettings settings,
        IActiveWorkspaceContext workspace,
        SshWorkspaceConnectionService ssh,
        CancellationToken cancellationToken)
    {
        var configured = FindSshWorkspace(settings, workspace)
            ?? throw new InvalidOperationException("SSH workspace settings are missing.");
        var request = await ssh.BuildRequestAsync(configured, cancellationToken).ConfigureAwait(false);
        var bridge = BridgeExecutablePath;
        if (!File.Exists(bridge))
        {
            throw new InvalidOperationException("SSH terminal bridge was not found.");
        }

        var handshake = SshPtyHandshakeServer.Start(request);
        var root = string.IsNullOrWhiteSpace(request.RemoteRoot) ? "/" : request.RemoteRoot;
        return new TerminalLaunch
        {
            StartupCommandLine = SshPtyHandshake.BuildCommandLine(bridge, handshake.PipeName),
            WorkingDirectory = root,
            Caption = $"{request.Username}@{request.Host} · {root}",
            IsRemote = true,
            RemoteHost = request.Host,
            Handshake = handshake
        };
    }

    private static WorkspaceSettings? FindSshWorkspace(AppSettings settings, IActiveWorkspaceContext workspace)
    {
        if (!string.IsNullOrWhiteSpace(workspace.WorkspaceId))
        {
            var byId = settings.Workspaces.FirstOrDefault(item =>
                string.Equals(item.Id, workspace.WorkspaceId, StringComparison.Ordinal));
            if (byId?.WorkspaceKind == WorkspaceKind.Ssh)
            {
                return byId;
            }
        }

        if (string.IsNullOrWhiteSpace(workspace.RootPath))
        {
            return null;
        }

        var root = RemotePathNormalizer.NormalizeRoot(workspace.RootPath);
        return settings.Workspaces.FirstOrDefault(item =>
            item.WorkspaceKind == WorkspaceKind.Ssh
            && string.Equals(RemotePathNormalizer.NormalizeRoot(item.RootPath), root, StringComparison.Ordinal));
    }

    public static TerminalThemeColors CreateThemeColors()
    {
        var chrome = AppThemeManager.Current.Chrome;
        return new TerminalThemeColors(
            Background: ToCss(chrome.Panel),
            Foreground: ToCss(chrome.Text),
            Cursor: ToCss(chrome.Accent),
            SelectionBackground: ToCss(chrome.Accent),
            ScrollThumb: AppThemeColor.ToRgba(chrome.ScrollThumb, chrome.ScrollThumbOpacity),
            Ansi: CampbellColorTable.Select(ToCssBgr).ToArray());
    }

    public static ITerminalPtySession StartSession(
        string commandLine,
        string? workingDirectory,
        short columns = 120,
        short rows = 30)
    {
        var session = new WindowsPseudoConsoleSession();
        var cwd = !string.IsNullOrWhiteSpace(workingDirectory) && Directory.Exists(workingDirectory)
            ? workingDirectory
            : null;
        session.Start(commandLine, cwd, columns, rows);
        return session;
    }

    public static void DisposeSession(ITerminalPtySession? session)
    {
        if (session is null)
        {
            return;
        }

        try
        {
            session.Dispose();
        }
        catch
        {
            // Best-effort teardown.
        }
    }

    private static string ToCss(Color color) =>
        $"#{color.R:X2}{color.G:X2}{color.B:X2}";

    private static string ToCssBgr(uint bgr)
    {
        var r = (bgr >> 0) & 0xFF;
        var g = (bgr >> 8) & 0xFF;
        var b = (bgr >> 16) & 0xFF;
        return $"#{r:X2}{g:X2}{b:X2}";
    }

    private static bool ExecutableExists(string fileName)
    {
        try
        {
            var system = Path.Combine(Environment.SystemDirectory, fileName);
            if (File.Exists(system))
            {
                return true;
            }
        }
        catch
        {
            // Fall through to PATH search.
        }

        try
        {
            var pathEnv = Environment.GetEnvironmentVariable("PATH");
            if (string.IsNullOrWhiteSpace(pathEnv))
            {
                return false;
            }

            foreach (var dir in pathEnv.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var full = Path.Combine(dir.Trim('"'), fileName);
                if (File.Exists(full))
                {
                    return true;
                }
            }
        }
        catch
        {
            return false;
        }

        return false;
    }
}

internal sealed record TerminalThemeColors(
    string Background,
    string Foreground,
    string Cursor,
    string SelectionBackground,
    string ScrollThumb,
    IReadOnlyList<string> Ansi);
