using System.Collections.Specialized;
using System.ComponentModel;
using System.Text.Json;
using System.Threading;
using System.Windows.Threading;
using Athlon.Agent.App.ViewModels;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Bridges <see cref="FileEditorViewModel"/> to the React CodeMirror 6 editor pane inside
/// the unified WebView shell.
/// </summary>
public sealed class EditorBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly MainShellViewModel _shell;
    private readonly Dispatcher _dispatcher;

    private EditorDocumentViewModel? _subscribedActive;
    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;
    /// <summary>True while applying an <c>editor.setContent</c> write from the page, so we do not
    /// echo the full document back on every keystroke (which would reset the CodeMirror cursor).</summary>
    private bool _applyingFromPage;

    public EditorBridgeHandler(
        WebBridgeDispatcher bridge,
        Func<string, Task> postJson,
        Func<bool> isReady,
        MainShellViewModel shell,
        Dispatcher dispatcher)
    {
        _bridge = bridge;
        _postJson = postJson;
        _isReady = isReady;
        _shell = shell;
        _dispatcher = dispatcher;

        RegisterMethods(_bridge);
        SubscribeHostEvents();

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    private FileEditorViewModel Editor => _shell.FileEditor;

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync("editor.getState", _ => BuildStateSnapshot());

        bridge.RegisterSync("editor.selectTab", parameters =>
        {
            var path = GetString(parameters, "path");
            if (!string.IsNullOrWhiteSpace(path))
            {
                var doc = Editor.FindOpenDocument(path);
                if (doc is not null)
                {
                    Editor.ActiveDocument = doc;
                }
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("editor.closeTab", async parameters =>
        {
            var path = GetString(parameters, "path");
            var doc = string.IsNullOrWhiteSpace(path)
                ? Editor.ActiveDocument
                : Editor.FindOpenDocument(path);
            await Editor.CloseTabAsync(doc).ConfigureAwait(true);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("editor.setContent", parameters =>
        {
            var path = GetString(parameters, "path");
            var content = GetString(parameters, "content") ?? string.Empty;
            var doc = string.IsNullOrWhiteSpace(path)
                ? Editor.ActiveDocument
                : Editor.FindOpenDocument(path);
            if (doc is not null && !doc.IsReadOnly && !string.Equals(doc.Content, content, StringComparison.Ordinal))
            {
                _applyingFromPage = true;
                try
                {
                    doc.Content = content;
                }
                finally
                {
                    _applyingFromPage = false;
                }
            }

            return new { ok = true, isDirty = doc?.IsDirty ?? false };
        });

        bridge.Register("editor.save", async parameters =>
        {
            var path = GetString(parameters, "path");
            var doc = string.IsNullOrWhiteSpace(path)
                ? Editor.ActiveDocument
                : Editor.FindOpenDocument(path);
            var saved = doc is not null && await Editor.SaveDocumentAsync(doc).ConfigureAwait(true);
            SchedulePushState();
            return new { ok = saved };
        });

        bridge.RegisterSync("editor.setViewMode", parameters =>
        {
            var mode = GetString(parameters, "mode");
            if (Editor.ActiveDocument is { CanPreview: true } doc)
            {
                doc.ViewMode = string.Equals(mode, "preview", StringComparison.OrdinalIgnoreCase)
                    ? EditorViewMode.Preview
                    : EditorViewMode.Code;
            }

            SchedulePushState();
            return new { ok = true };
        });
    }

    private void SubscribeHostEvents()
    {
        Editor.PropertyChanged += OnEditorPropertyChanged;
        Editor.Tabs.CollectionChanged += OnTabsChanged;
        AttachActiveDocument(Editor.ActiveDocument);
    }

    private void AttachActiveDocument(EditorDocumentViewModel? doc)
    {
        if (ReferenceEquals(_subscribedActive, doc))
        {
            return;
        }

        if (_subscribedActive is not null)
        {
            _subscribedActive.PropertyChanged -= OnActiveDocumentPropertyChanged;
        }

        _subscribedActive = doc;
        if (_subscribedActive is not null)
        {
            _subscribedActive.PropertyChanged += OnActiveDocumentPropertyChanged;
        }
    }

    private void OnEditorPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(FileEditorViewModel.ActiveDocument))
        {
            AttachActiveDocument(Editor.ActiveDocument);
        }

        SchedulePushState();
    }

    private void OnTabsChanged(object? sender, NotifyCollectionChangedEventArgs e) =>
        SchedulePushState();

    private void OnActiveDocumentPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_applyingFromPage)
        {
            return;
        }

        // Do not push on Content alone: page-driven edits are suppressed above, and host-side
        // reloads also flip IsDirty / TabTitle which is enough to refresh the snapshot.
        if (e.PropertyName is nameof(EditorDocumentViewModel.IsDirty)
            or nameof(EditorDocumentViewModel.TabTitle)
            or nameof(EditorDocumentViewModel.ViewMode)
            or nameof(EditorDocumentViewModel.IsReadOnly))
        {
            SchedulePushState();
        }
    }

    public void SchedulePushState()
    {
        if (_disposed || _pushScheduled || !_isReady())
        {
            return;
        }

        _pushScheduled = true;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _pushScheduled = false;
            if (_disposed || !_isReady())
            {
                return;
            }

            var version = Interlocked.Increment(ref _stateVersion);
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch("editor", version, BuildStateSnapshot()));
        }));
    }

    public object BuildStateSnapshot()
    {
        var active = Editor.ActiveDocument;
        return new
        {
            hasOpenTabs = Editor.HasOpenTabs,
            activePath = active?.FilePath,
            tabs = Editor.Tabs.Select(t => new
            {
                path = t.FilePath,
                displayName = t.DisplayName,
                tabTitle = t.TabTitle,
                pathLabel = t.PathLabel,
                isDirty = t.IsDirty,
                isReadOnly = t.IsReadOnly,
                canPreview = t.CanPreview,
                isMarkdown = t.IsMarkdownFile,
                isHtml = t.IsHtmlFile,
                viewMode = t.ViewMode == EditorViewMode.Preview ? "preview" : "code",
            }).ToArray(),
            active = active is null
                ? null
                : new
                {
                    path = active.FilePath,
                    displayName = active.DisplayName,
                    pathLabel = active.PathLabel,
                    content = active.Content,
                    isDirty = active.IsDirty,
                    isReadOnly = active.IsReadOnly,
                    canPreview = active.CanPreview,
                    isMarkdown = active.IsMarkdownFile,
                    isHtml = active.IsHtmlFile,
                    viewMode = active.ViewMode == EditorViewMode.Preview ? "preview" : "code",
                }
        };
    }

    private static string? GetString(JsonElement? parameters, string name) =>
        parameters is { ValueKind: JsonValueKind.Object } p
        && p.TryGetProperty(name, out var el)
        && el.ValueKind == JsonValueKind.String
            ? el.GetString()
            : null;

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Editor.PropertyChanged -= OnEditorPropertyChanged;
        Editor.Tabs.CollectionChanged -= OnTabsChanged;
        AttachActiveDocument(null);
    }
}
