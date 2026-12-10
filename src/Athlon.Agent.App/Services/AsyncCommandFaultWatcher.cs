using System.ComponentModel;
using System.Reflection;
using System.Windows;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.Input;

namespace Athlon.Agent.App.Services;

/// <summary>
/// Observes <see cref="IAsyncRelayCommand.ExecutionTask"/> faults and reports them to the shell
/// error banner with a Resume callback that re-executes the same command.
/// </summary>
public sealed class AsyncCommandFaultWatcher
{
    private readonly IShellErrorPresenter _presenter;
    private readonly HashSet<object> _attachedViewModels = [];
    private readonly HashSet<IAsyncRelayCommand> _attachedCommands = [];

    public AsyncCommandFaultWatcher(IShellErrorPresenter presenter)
    {
        _presenter = presenter;
    }

    public void Attach(object viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        if (!_attachedViewModels.Add(viewModel))
        {
            return;
        }

        foreach (var property in viewModel.GetType()
                     .GetProperties(BindingFlags.Instance | BindingFlags.Public)
                     .Where(static property =>
                         typeof(IAsyncRelayCommand).IsAssignableFrom(property.PropertyType)
                         && property.GetIndexParameters().Length == 0
                         && property.GetMethod is not null))
        {
            IAsyncRelayCommand? command;
            try
            {
                command = property.GetValue(viewModel) as IAsyncRelayCommand;
            }
            catch
            {
                continue;
            }

            if (command is null || !_attachedCommands.Add(command))
            {
                continue;
            }

            command.PropertyChanged += OnCommandPropertyChanged;
        }
    }

    private void OnCommandPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender is not IAsyncRelayCommand command)
        {
            return;
        }

        if (e.PropertyName is not null
            && e.PropertyName.Length > 0
            && e.PropertyName != nameof(IAsyncRelayCommand.ExecutionTask))
        {
            return;
        }

        var task = command.ExecutionTask;
        if (task is null)
        {
            return;
        }

        _ = ObserveAsync(command, task);
    }

    private async Task ObserveAsync(IAsyncRelayCommand command, Task task)
    {
        try
        {
            await task.ConfigureAwait(true);
        }
        catch (Exception ex)
        {
            ReportFault(command, ex);
        }
    }

    private void ReportFault(IAsyncRelayCommand command, Exception exception)
    {
        void Show()
        {
            _presenter.Show(exception, () => command.ExecuteAsync(parameter: null));
        }

        var dispatcher = Application.Current?.Dispatcher;
        if (dispatcher is null || dispatcher.CheckAccess())
        {
            Show();
            return;
        }

        dispatcher.Invoke(Show, DispatcherPriority.Normal);
    }
}
