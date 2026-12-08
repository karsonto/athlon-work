using Athlon.Agent.App.ViewModels;
using Athlon.Agent.Mcp;

namespace Athlon.Agent.Tests;

/// <summary>State the right-hand workspace panels (Changes, Skills/MCP) render from.</summary>
public sealed class WorkspacePanelViewModelTests
{
    [Fact]
    public void Changes_tab_starts_empty_and_reports_files_once_shown()
    {
        var tab = new ChangesWorkspaceTabViewModel("Changes");
        Assert.False(tab.HasFiles);

        tab.Show([new ModifiedFileViewModel("src/App.tsx", "file_edit", ModifiedFileStatus.Succeeded)], null);
        Assert.True(tab.HasFiles);

        tab.Show([], null);
        Assert.False(tab.HasFiles);
    }

    [Fact]
    public void Changes_file_header_splits_file_name_from_folder()
    {
        var tab = new ChangesWorkspaceTabViewModel("Changes");

        tab.Show(
            [
                new ModifiedFileViewModel("src/app/Program.cs", "file_edit", ModifiedFileStatus.Succeeded),
                new ModifiedFileViewModel("README.md", "file_write", ModifiedFileStatus.Succeeded)
            ],
            null);

        var headers = tab.Rows.OfType<ChangesFileHeaderRowViewModel>().ToList();
        Assert.Equal(2, headers.Count);
        Assert.Equal("Program.cs", headers[0].FileName);
        Assert.Equal("src/app", headers[0].DirectoryPath);
        Assert.Equal("src/app/Program.cs", headers[0].RelativePath);
        Assert.Equal("README.md", headers[1].FileName);
        Assert.Equal(string.Empty, headers[1].DirectoryPath);
    }

    [Fact]
    public void Mcp_server_with_failed_connection_is_an_error_and_shows_the_reason()
    {
        var status = new McpServerStatus("github", McpConnectionState.Error, "stdio", [], "spawn ENOENT");

        var server = new McpSidebarServerViewModel("github", enabled: true, status);

        Assert.True(server.IsError);
        Assert.True(server.IsWarning);
        Assert.False(server.IsHealthy);
        Assert.EndsWith("spawn ENOENT", server.Summary, StringComparison.Ordinal);
    }

    [Fact]
    public void Mcp_server_that_is_disabled_or_connecting_is_not_an_error()
    {
        var failed = new McpServerStatus("github", McpConnectionState.Error, "stdio", [], "spawn ENOENT");
        var connecting = new McpServerStatus("github", McpConnectionState.Connecting, "stdio", []);

        Assert.False(new McpSidebarServerViewModel("github", enabled: false, failed).IsError);
        Assert.False(new McpSidebarServerViewModel("github", enabled: true, connecting).IsError);
        Assert.False(new McpSidebarServerViewModel("github", enabled: true, status: null).IsError);
    }
}
