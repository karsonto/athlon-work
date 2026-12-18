using System.Windows;
using System.Windows.Input;
using System.Windows.Threading;
using Athlon.Agent.App.Services.ComputerUse;
using Athlon.Agent.App.ViewModels;
using Athlon.Agent.App.Resources;

namespace Athlon.Agent.App.Windows;

/// <summary>
/// Floating monitor for Computer Use: the latest frame the agent captured from, the last few desktop
/// actions it took, and a stop button.
///
/// It deliberately has no input box. Instructions belong in the chat composer, which the agent
/// already reads; a second composer split the user's attention and had to be kept in sync with the
/// one that actually drives the run. What was missing was the opposite of input — visibility.
/// </summary>
public partial class ComputerUseMonitorWindow : Window
{
    private const int MaxActionLines = 4;

    private readonly MainShellViewModel _shell;
    private readonly ComputerUseMonitorFeed _feed;
    private readonly DispatcherTimer _refresh;

    public ComputerUseMonitorWindow(MainShellViewModel shell, ComputerUseMonitorFeed feed)
    {
        _shell = shell;
        _feed = feed;
        InitializeComponent();
        DataContext = shell;

        _feed.Updated += OnFrameUpdated;
        _refresh = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(600) };
        _refresh.Tick += OnRefreshTick;
        _refresh.Start();
        Loaded += (_, _) => Refresh();
        Closed += OnClosed;
    }

    private void OnClosed(object? sender, EventArgs e)
    {
        _refresh.Stop();
        _refresh.Tick -= OnRefreshTick;
        _feed.Updated -= OnFrameUpdated;
    }

    private void OnFrameUpdated(object? sender, EventArgs e)
    {
        if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
        {
            Dispatcher.BeginInvoke(Refresh);
        }
    }

    private void OnRefreshTick(object? sender, EventArgs e) => Refresh();

    private void Refresh()
    {
        if (Thumbnail.Source is null || !ReferenceEquals(Thumbnail.Source, _feed.Current))
        {
            Thumbnail.Source = _feed.Current;
        }

        StopButton.IsEnabled = _shell.IsBusy;
        StatusText.Text = _shell.IsBusy
            ? Strings.Get("ComputerUse_MonitorBusy")
            : Strings.Get("ComputerUse_MonitorIdle");
        Actions.ItemsSource = RecentActions();
    }

    private IReadOnlyList<string> RecentActions()
    {
        var lines = new List<string>(MaxActionLines);
        for (var index = _shell.Messages.Count - 1; index >= 0 && lines.Count < MaxActionLines; index--)
        {
            var line = _shell.Messages[index].ComputerUseActionLine;
            if (!string.IsNullOrEmpty(line))
            {
                lines.Add(line);
            }
        }

        return lines;
    }

    private void Header_OnMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
        {
            DragMove();
        }
    }

    private void CloseButton_OnClick(object sender, RoutedEventArgs e) => Close();

    private void StopButton_OnClick(object sender, RoutedEventArgs e)
    {
        if (_shell.StopCommand.CanExecute(null))
        {
            _shell.StopCommand.Execute(null);
        }
    }
}
