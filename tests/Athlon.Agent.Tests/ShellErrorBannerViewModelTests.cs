using System.Net.Http;
using Athlon.Agent.App.Services;
using Athlon.Agent.App.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.Tests;

public sealed class ShellErrorBannerViewModelTests
{
    [Fact]
    public void Show_WithoutRetry_HidesResume()
    {
        var banner = new ShellErrorBannerViewModel();
        banner.Show("boom");

        Assert.True(banner.IsErrorBannerVisible);
        Assert.Equal("boom", banner.ErrorBannerMessage);
        Assert.False(banner.CanResume);
        Assert.False(banner.ResumeCommand.CanExecute(null));
    }

    [Fact]
    public async Task Resume_ReinvokesCallback_AndDismissesOnSuccess()
    {
        var banner = new ShellErrorBannerViewModel();
        var calls = 0;
        banner.Show("fail", () =>
        {
            calls++;
            return Task.CompletedTask;
        });

        await banner.ResumeCommand.ExecuteAsync(null);

        Assert.Equal(1, calls);
        Assert.False(banner.IsErrorBannerVisible);
    }

    [Fact]
    public async Task Resume_WhenCallbackFails_KeepsBannerVisible()
    {
        var banner = new ShellErrorBannerViewModel();
        banner.Show("fail", () => throw new InvalidOperationException("still down"));

        await banner.ResumeCommand.ExecuteAsync(null);

        Assert.True(banner.IsErrorBannerVisible);
        Assert.Contains("still down", banner.ErrorBannerMessage, StringComparison.Ordinal);
        Assert.True(banner.CanResume);
        Assert.False(banner.IsResuming);
    }
}

public sealed class AsyncCommandFaultWatcherTests
{
    [Fact]
    public async Task Attach_ReportsFaultedAsyncCommand_WithResume()
    {
        var banner = new ShellErrorBannerViewModel();
        var watcher = new AsyncCommandFaultWatcher(banner);
        var vm = new FaultingCommandViewModel();
        watcher.Attach(vm);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => vm.BoomCommand.ExecuteAsync(null));

        await Task.Yield();
        await Task.Delay(50);

        Assert.True(banner.IsErrorBannerVisible);
        Assert.True(banner.CanResume);
        Assert.Contains("boom", banner.ErrorBannerMessage, StringComparison.OrdinalIgnoreCase);
    }
}

public sealed class FaultingCommandViewModel : ObservableObject
{
    public FaultingCommandViewModel()
    {
        BoomCommand = new AsyncRelayCommand(
            () => Task.FromException(new InvalidOperationException("boom")),
            AsyncRelayCommandOptions.FlowExceptionsToTaskScheduler);
    }

    public IAsyncRelayCommand BoomCommand { get; }
}

public sealed class RecoverableExceptionTests
{
    [Fact]
    public void IsModelConnectivityFailure_DetectsHttpRequestException()
    {
        Assert.True(RecoverableException.IsModelConnectivityFailure(new HttpRequestException("down")));
        Assert.False(RecoverableException.IsModelConnectivityFailure(new InvalidOperationException("local")));
    }
}
