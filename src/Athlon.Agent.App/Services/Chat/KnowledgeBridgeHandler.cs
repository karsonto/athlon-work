using System.ComponentModel;
using System.Collections.Specialized;
using System.Text.Json;
using System.Windows.Threading;
using Athlon.Agent.App.Navigation;
using Athlon.Agent.App.ViewModels;
using Microsoft.Web.WebView2.Core;

namespace Athlon.Agent.App.Services.Chat;

/// <summary>
/// Bridges the React Knowledge page to <see cref="KnowledgeViewModel"/>.
/// Indexing, OCR, and the graph window stay on the host.
/// </summary>
public sealed class KnowledgeBridgeHandler : IDisposable
{
    private readonly WebBridgeDispatcher _bridge;
    private readonly Func<string, Task> _postJson;
    private readonly Func<bool> _isReady;
    private readonly MainShellViewModel _shell;
    private readonly Dispatcher _dispatcher;
    private long _stateVersion;
    private bool _pushScheduled;
    private bool _disposed;

    public KnowledgeBridgeHandler(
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
        var vm = _shell.KnowledgePageVm;
        vm.PropertyChanged += OnVmPropertyChanged;
        vm.KnowledgeDataChanged += OnKnowledgeDataChanged;
        vm.DocumentTree.CollectionChanged += OnTreeChanged;

        if (_isReady())
        {
            SchedulePushState();
        }
    }

    private KnowledgeViewModel Vm => _shell.KnowledgePageVm;

    private void RegisterMethods(WebBridgeDispatcher bridge)
    {
        bridge.RegisterSync("knowledge.getState", _ => BuildStateSnapshot());

        bridge.RegisterSync("knowledge.navigateChat", _ =>
        {
            _shell.CurrentPage = AppPage.Chat;
            return new { ok = true };
        });

        bridge.Register("knowledge.refresh", async _ =>
        {
            await Vm.RefreshAsync().ConfigureAwait(true);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("knowledge.selectNode", parameters =>
        {
            var node = ResolveNode(parameters);
            if (node is null)
            {
                return new { ok = false, error = "node not found" };
            }

            Vm.SelectTreeNode(node);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("knowledge.setOptions", parameters =>
        {
            if (TryGetBool(parameters, "ocrEnabled", out var ocr))
            {
                Vm.OcrEnabled = ocr;
            }

            if (TryGetBool(parameters, "splitByPageEnabled", out var split))
            {
                Vm.SplitByPageEnabled = split;
            }

            if (TryGetBool(parameters, "graphEnabled", out var graph))
            {
                Vm.GraphEnabled = graph;
            }

            if (TryGetString(parameters, "entityTypesText", out var entityTypes))
            {
                Vm.EntityTypesText = entityTypes;
                Vm.CommitEntityTypes();
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("knowledge.setModuleDraft", parameters =>
        {
            ApplyModuleFields(parameters);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.addModule", async parameters =>
        {
            ApplyModuleFields(parameters);
            if (Vm.AddModuleCommand.CanExecute(null))
            {
                await Vm.AddModuleCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.saveModule", async parameters =>
        {
            var moduleId = GetString(parameters, "moduleId");
            if (!string.IsNullOrWhiteSpace(moduleId))
            {
                var node = FindNode(moduleId, null);
                if (node is not null)
                {
                    Vm.SelectTreeNode(node);
                }
            }

            ApplyModuleFields(parameters);
            if (Vm.SaveSelectedModuleCommand.CanExecute(null))
            {
                await Vm.SaveSelectedModuleCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.deleteNode", async parameters =>
        {
            var node = ResolveNode(parameters);
            if (node is null)
            {
                return new { ok = false, error = "node not found" };
            }

            if (Vm.DeleteTreeNodeCommand.CanExecute(node))
            {
                await Vm.DeleteTreeNodeCommand.ExecuteAsync(node).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.importFiles", async (parameters, additionalObjects) =>
        {
            var paths = CollectPaths(parameters, additionalObjects);
            if (paths.Count > 0)
            {
                await Vm.ImportDocumentsAsync(paths).ConfigureAwait(true);
                SchedulePushState();
                return new { ok = true, count = paths.Count };
            }

            if (Vm.UploadDocumentsCommand.CanExecute(null))
            {
                // Host OpenFileDialog with the knowledge upload filter and title.
                await Vm.UploadDocumentsCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.reindex", async _ =>
        {
            if (Vm.SelectedDocument is null)
            {
                return new { ok = false, error = "no document selected" };
            }

            if (Vm.ReindexSelectedDocumentCommand.CanExecute(null))
            {
                await Vm.ReindexSelectedDocumentCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.rebuildGraph", async _ =>
        {
            if (!Vm.CanRebuildGraph())
            {
                return new { ok = false, error = "cannot rebuild graph" };
            }

            if (Vm.RebuildGraphCommand.CanExecute(null))
            {
                await Vm.RebuildGraphCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.viewGraph", async _ =>
        {
            if (!Vm.CanViewGraph())
            {
                return new { ok = false, error = "graph unavailable" };
            }

            await Vm.ViewGraphAsync().ConfigureAwait(true);
            SchedulePushState();
            return new { ok = true };
        });

        bridge.Register("knowledge.testSearch", async parameters =>
        {
            if (TryGetString(parameters, "query", out var query))
            {
                Vm.SearchQuery = query;
            }

            if (Vm.TestSearchCommand.CanExecute(null))
            {
                await Vm.TestSearchCommand.ExecuteAsync(null).ConfigureAwait(true);
            }

            SchedulePushState();
            return new { ok = true, results = Vm.SearchResults };
        });

        bridge.RegisterSync("knowledge.setSearchQuery", parameters =>
        {
            if (TryGetString(parameters, "query", out var query))
            {
                Vm.SearchQuery = query;
            }

            SchedulePushState();
            return new { ok = true };
        });

        bridge.RegisterSync("knowledge.getPreview", _ =>
        {
            var preview = Vm.GetDocumentPreview();
            SchedulePushState();
            return new { ok = true, documentPreview = preview };
        });
    }

    private void ApplyModuleFields(JsonElement? parameters)
    {
        if (TryGetString(parameters, "name", out var name) || TryGetString(parameters, "moduleName", out name))
        {
            Vm.ModuleName = name;
        }

        if (TryGetString(parameters, "description", out var description)
            || TryGetString(parameters, "moduleDescription", out description))
        {
            Vm.ModuleDescription = description;
        }
    }

    private KnowledgeTreeNodeViewModel? ResolveNode(JsonElement? parameters)
    {
        var moduleId = GetString(parameters, "moduleId");
        var documentId = GetString(parameters, "documentId");
        var id = GetString(parameters, "id") ?? GetString(parameters, "nodeId");
        if (!string.IsNullOrWhiteSpace(id))
        {
            if (id.StartsWith("module:", StringComparison.OrdinalIgnoreCase))
            {
                moduleId ??= id["module:".Length..];
            }
            else if (id.StartsWith("document:", StringComparison.OrdinalIgnoreCase))
            {
                documentId ??= id["document:".Length..];
            }
            else if (id.StartsWith("doc:", StringComparison.OrdinalIgnoreCase))
            {
                documentId ??= id["doc:".Length..];
            }
            else if (string.IsNullOrWhiteSpace(moduleId) && string.IsNullOrWhiteSpace(documentId))
            {
                return FindByRawId(id);
            }
        }

        return FindNode(moduleId, documentId);
    }

    private KnowledgeTreeNodeViewModel? FindNode(string? moduleId, string? documentId)
    {
        if (!string.IsNullOrWhiteSpace(documentId))
        {
            foreach (var moduleNode in Vm.DocumentTree)
            {
                var doc = moduleNode.Children.FirstOrDefault(child =>
                    child.Document is not null
                    && string.Equals(child.Document.Document.Id, documentId, StringComparison.OrdinalIgnoreCase));
                if (doc is not null)
                {
                    return doc;
                }
            }

            return null;
        }

        if (string.IsNullOrWhiteSpace(moduleId))
        {
            return null;
        }

        return Vm.DocumentTree.FirstOrDefault(moduleNode =>
            moduleNode.Module is not null
            && string.Equals(moduleNode.Module.Module.Id, moduleId, StringComparison.OrdinalIgnoreCase));
    }

    private KnowledgeTreeNodeViewModel? FindByRawId(string id)
    {
        KnowledgeTreeNodeViewModel? moduleHit = null;
        foreach (var moduleNode in Vm.DocumentTree)
        {
            foreach (var child in moduleNode.Children)
            {
                if (child.Document is not null
                    && (string.Equals(child.Document.Document.Id, id, StringComparison.OrdinalIgnoreCase)
                        || string.Equals(child.DisplayName, id, StringComparison.OrdinalIgnoreCase)))
                {
                    return child;
                }
            }

            if (moduleHit is null
                && moduleNode.Module is not null
                && (string.Equals(moduleNode.Module.Module.Id, id, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(moduleNode.DisplayName, id, StringComparison.OrdinalIgnoreCase)))
            {
                moduleHit = moduleNode;
            }
        }

        return moduleHit;
    }

    public object BuildStateSnapshot() => Vm.BuildStateSnapshot();

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e) => SchedulePushState();

    private void OnKnowledgeDataChanged() => SchedulePushState();

    private void OnTreeChanged(object? sender, NotifyCollectionChangedEventArgs e) => SchedulePushState();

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
            _ = _postJson(WebBridgeDispatcher.SerializeStatePatch("knowledge", version, BuildStateSnapshot()));
        }));
    }

    private static string? GetString(JsonElement? parameters, string name) =>
        TryGetString(parameters, name, out var value) ? value : null;

    private static bool TryGetString(JsonElement? parameters, string name, out string value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind == JsonValueKind.String)
        {
            value = el.GetString() ?? string.Empty;
            return true;
        }

        value = string.Empty;
        return false;
    }

    private static bool TryGetBool(JsonElement? parameters, string name, out bool value)
    {
        if (parameters is { ValueKind: JsonValueKind.Object } p
            && p.TryGetProperty(name, out var el)
            && el.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            value = el.GetBoolean();
            return true;
        }

        value = false;
        return false;
    }

    private static List<string> CollectPaths(JsonElement? parameters, IReadOnlyList<object>? additionalObjects)
    {
        var paths = GetStringArray(parameters, "filePaths");
        if (additionalObjects is not null)
        {
            foreach (var obj in additionalObjects)
            {
                if (obj is CoreWebView2File file && !string.IsNullOrWhiteSpace(file.Path))
                {
                    paths.Add(file.Path);
                }
            }
        }

        return paths
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static List<string> GetStringArray(JsonElement? parameters, string name)
    {
        if (parameters is not { ValueKind: JsonValueKind.Object } p
            || !p.TryGetProperty(name, out var el)
            || el.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return el.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString())
            .Where(s => !string.IsNullOrWhiteSpace(s))
            .Cast<string>()
            .ToList();
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        Vm.PropertyChanged -= OnVmPropertyChanged;
        Vm.KnowledgeDataChanged -= OnKnowledgeDataChanged;
        Vm.DocumentTree.CollectionChanged -= OnTreeChanged;
    }
}
