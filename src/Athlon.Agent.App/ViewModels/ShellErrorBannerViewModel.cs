using System.Windows;
using System.Windows.Threading;
using Athlon.Agent.App.Services;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.ViewModels;

/// <summary>
/// Slim bottom-left recoverable error banner (Dismiss + Resume).
/// </summary>
public sealed partial class ShellErrorBannerViewModel : ObservableObject, IShellErrorPresenter
{
    private Func<Task>? _retry;
    private int _showGeneration;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    [NotifyCanExecuteChangedFor(nameof(DismissBannerCommand))]
    private bool isErrorBannerVisible;

    [ObservableProperty]
    private string errorBannerMessage = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    private bool canResume;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ResumeCommand))]
    [NotifyCanExecuteChangedFor(nameof(DismissBannerCommand))]
    private bool isResuming;

    public bool CanDismissBanner => IsErrorBannerVisible && !IsResuming;

    public bool CanExecuteResume => IsErrorBannerVisible && CanResume && !IsResuming && _retry is not null;

    public void Show(Exception exception, Func<Task>? retry = null) =>
        Show(FormatException(exception), retry);

    public void Show(string message, Func<Task>? retry = null)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return;
        }

        void Apply()
        {
            _showGeneration++;
            _retry = retry;
            ErrorBannerMessage = message.Trim();
            CanResume = retry is not null;
            IsResuming = false;
            IsErrorBannerVisible = true;
            ResumeCommand.NotifyCanExecuteChanged();
            DismissBannerCommand.NotifyCanExecuteChanged();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Apply();
            return;
        }

        dispatcher.Invoke(Apply, DispatcherPriority.Normal);
    }

    public void Dismiss()
    {
        void Apply()
        {
            _showGeneration++;
            _retry = null;
            IsResuming = false;
            CanResume = false;
            IsErrorBannerVisible = false;
            ErrorBannerMessage = string.Empty;
            ResumeCommand.NotifyCanExecuteChanged();
            DismissBannerCommand.NotifyCanExecuteChanged();
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Apply();
            return;
        }

        dispatcher.Invoke(Apply, DispatcherPriority.Normal);
    }

    [RelayCommand(CanExecute = nameof(CanDismissBanner))]
    private void DismissBanner() => Dismiss();

    [RelayCommand(CanExecute = nameof(CanExecuteResume), FlowExceptionsToTaskScheduler = true)]
    private async Task ResumeAsync()
    {
        var retry = _retry;
        if (retry is null || IsResuming)
        {
            return;
        }

        var generation = _showGeneration;
        IsResuming = true;
        try
        {
            await retry().ConfigureAwait(true);
            if (generation == _showGeneration)
            {
                Dismiss();
            }
        }
        catch (Exception ex)
        {
            if (generation == _showGeneration)
            {
                Show(ex, retry);
            }
        }
        finally
        {
            if (generation == _showGeneration && IsErrorBannerVisible)
            {
                IsResuming = false;
            }
        }
    }

    private static string FormatException(Exception exception)
    {
        var message = exception.GetBaseException().Message;
        return string.IsNullOrWhiteSpace(message) ? exception.GetType().Name : message.Trim();
    }
}
