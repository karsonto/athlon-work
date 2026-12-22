using System.Security.Cryptography;
using System.Windows.Automation;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Infrastructure;

namespace Athlon.Agent.App.Services.ComputerUse;

public sealed partial class ComputerUseAutomationHost(
    ComputerUseCaptureService captureService,
    IComputerUseUiBackend uiBackend,
    IComputerUseInputBackend inputService,
    ComputerUseCaptureGate captureGate,
    IImageAttachmentStore imageAttachmentStore,
    IAgentRunContextAccessor runContextAccessor,
    AuditLogService auditLog,
    AppSettings settings,
    IImageAttachmentPruner attachmentPruner,
    ICuaActivityHighlighter? activityHighlighter = null,
    ComputerUsePointerGate? pointerGate = null,
    IComputerUseWindowCapture? windowCapture = null,
    ComputerUseMirrorTargetStore? mirrorTargets = null) : IComputerUseAutomationHost
{
    private readonly ComputerUseSettings _settings = settings.ComputerUse;
    private readonly SemaphoreSlim _operationGate = new(1, 1);
    private readonly SemaphoreSlim _uiaSlots = new(
        Math.Max(1, settings.ComputerUse.UiaMaxConcurrentCalls),
        Math.Max(1, settings.ComputerUse.UiaMaxConcurrentCalls));
    private FrameState? _latestFrame;

    /// <summary>
    /// The last picture actually handed to the model, kept so an unchanged desktop can be returned
    /// without encoding another JPEG. Distinct from <see cref="_latestFrame"/>, which is cleared
    /// when an action burns the coordinate frame but the pixels may still be the ones just shown.
    /// </summary>
    private DeliveredFrame? _delivered;

    private CancellationTokenSource _abortCts = new();

    /// <inheritdoc />
    public void Abort()
    {
        var next = new CancellationTokenSource();
        var previous = Interlocked.Exchange(ref _abortCts, next);
        try
        {
            previous.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // A prior Abort already tore this source down.
        }

        try
        {
            previous.Dispose();
        }
        catch (ObjectDisposedException)
        {
        }

        // Gate-free: Stop must not wait for the interact that holds _operationGate.
        try
        {
            inputService.Abort();
        }
        catch (Exception)
        {
            // Best-effort; turn cleanup still calls ReleaseInputsAsync.
        }

        _latestFrame = null;
        _delivered = null;
    }

    /// <inheritdoc />
    public void KeepAgentInForeground()
    {
        if (!_settings.KeepAgentInForeground)
        {
            return;
        }

        try
        {
            ComputerUseAgentForeground.BringMainWindowToFront();
        }
        catch (Exception)
        {
            // Best-effort: never fail a CU step because z-order restore refused.
        }
    }

    private CancellationTokenSource LinkWithAbort(CancellationToken cancellationToken) =>
        CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _abortCts.Token);

    public async Task<ComputerUseObservation> ObserveAsync(
        ComputerUseObserveRequest request,
        CancellationToken cancellationToken = default)
    {
        using var linked = LinkWithAbort(cancellationToken);
        var ct = linked.Token;
        await _operationGate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var phaseTimings = new ComputerUsePhaseTimings();
            var started = ComputerUseTiming.Stamp();
            var observation = await ObserveCoreAsync(request, phaseTimings, ct)
                .ConfigureAwait(false);
            phaseTimings.TotalMs = ComputerUseTiming.ElapsedMs(started);
            await auditLog.WriteAsync(
                "cua",
                new
                {
                    observation.FrameId,
                    observation.Left,
                    observation.Top,
                    observation.Width,
                    observation.Height,
                    observation.ImageWidth,
                    observation.ImageHeight,
                    observation.ForegroundWindowTitle,
                    observation.ForegroundProcessName,
                    ui_tree_nodes = phaseTimings.UiTreeNodes,
                    ui_tree_included = request.IncludeUiTree,
                    max_tree_depth = phaseTimings.MaxTreeDepth,
                    max_nodes = phaseTimings.MaxNodes,
                    timings = phaseTimings.ToPayload()
                },
                ct).ConfigureAwait(false);
            return observation;
        }
        finally
        {
            // Edge/Chrome steal focus on launch and sometimes on first paint; put 灵枢 back so the
            // user keeps chatting while CU works on a background window frame.
            KeepAgentInForeground();
            _operationGate.Release();
        }
    }


    private sealed record CapturedState(
        ComputerUseCapturedDesktop Desktop,
        ComputerUseUiCaptureResult Ui,
        ComputerUseObserveTarget? ObserveTarget = null,
        // Set when the accessibility tree could not be read. The frame stays usable: a screenshot and
        // an accessibility read are independent capabilities, and coupling them meant one slow UIA
        // provider cost the model every piece of evidence at once instead of just the tree.
        string? UiTreeError = null,
        // True when the walk hit its budget or a control vanished mid-read, so the rows are a subset.
        bool UiTreePartial = false,
        // Window the observation targeted. Background input must post here — never to the UIA
        // "foreground" handle, which is often the agent shell while the user stays in chat.
        nint TargetWindowHandle = 0);

    private sealed record FrameState(
        string FrameId,
        string SessionId,
        string RunId,
        int Left,
        int Top,
        int Width,
        int Height,
        int CaptureWidth,
        int CaptureHeight,
        int ImageWidth,
        int ImageHeight,
        double DpiScale,
        int CursorX,
        int CursorY,
        string ForegroundWindowTitle,
        string ForegroundProcessName,
        nint ForegroundWindowHandle,
        DateTimeOffset CreatedAt,
        string UiToken,
        IReadOnlyCollection<string> ElementIds,
        ComputerUseObserveTarget? ObserveTarget = null,
        // The space this frame's pixels actually describe, recorded when it was captured. Interact
        // compares it against the space the caller's coordinates assume; without the recorded value
        // there was nothing to compare, so a frame could be acted on under different units.
        string? CoordinateSpace = null,
        // False when this frame was produced without a picture: a keyboard-only action with
        // screenshot suppression reuses the previous geometry, so the frame carries coordinates but
        // no image the caller has seen. A pointer action on such a frame is aimed at a picture that
        // was never delivered, which is what ScreenshotRequired reports.
        bool HasScreenshot = true,
        // Handle ResolveDesktopCapture picked for this observation. Posted Level-4 input uses this
        // exclusively; ForegroundWindowHandle is only for cursor-monitor freshness gates.
        nint TargetWindowHandle = 0,
        IReadOnlyDictionary<string, ComputerUseElementIdentity>? Elements = null,
        ulong? Signature = null);

    /// <summary>Picture and tree last returned to the model, plus when their pixels were last checked.</summary>
    private sealed class DeliveredFrame
    {
        public required FrameState Frame { get; init; }

        public ImageAttachment? Screenshot { get; init; }

        public string UiTreeJson { get; init; } = "[]";

        public ulong Signature { get; init; }

        public DateTimeOffset VerifiedAt { get; set; }

        public string? UiTreeError { get; init; }

        public bool UiTreePartial { get; init; }

        public string? CaptureVia { get; init; }
    }

    private sealed record ClickPoint(int X, int Y);

    /// <summary>Physical desktop rectangle used to outline an action target before it runs.</summary>
    private sealed record ElementOutline(int X, int Y, int Width, int Height);

    private sealed record WaitEvaluation(
        bool Satisfied,
        string? Hash,
        int StableSamples);
}
