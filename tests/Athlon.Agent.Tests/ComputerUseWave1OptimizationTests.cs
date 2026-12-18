using System.Text.Json;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Athlon.Agent.App.Services.Browser;
using Athlon.Agent.App.Services.ComputerUse;
using Athlon.Agent.Core;
using Athlon.Agent.Core.ComputerUse;
using Athlon.Agent.Infrastructure.ComputerUse;

namespace Athlon.Agent.Tests;

public sealed class ComputerUseWave1OptimizationTests
{
    [Fact]
    public void ImageToPhysical_MapsWithScaleAndMonitorOrigin()
    {
        var (x, y) = ComputerUseCoordinateMapper.ImageToPhysical(
            imageX: 100,
            imageY: 50,
            monitorLeft: 1920,
            monitorTop: 0,
            captureWidth: 3840,
            captureHeight: 2160,
            imageWidth: 1600,
            imageHeight: 900);

        Assert.Equal(1920 + 240, x);
        Assert.Equal(120, y);
    }

    [Fact]
    public void ImageToPhysical_IdentityWhenImageMatchesCapture()
    {
        var (x, y) = ComputerUseCoordinateMapper.ImageToPhysical(
            imageX: 10,
            imageY: 20,
            monitorLeft: 100,
            monitorTop: 200,
            captureWidth: 800,
            captureHeight: 600,
            imageWidth: 800,
            imageHeight: 600);

        Assert.Equal(110, x);
        Assert.Equal(220, y);
    }

    [Fact]
    public void PhysicalToImage_IsInverseOfImageToPhysical()
    {
        var (physicalX, physicalY) = ComputerUseCoordinateMapper.ImageToPhysical(
            imageX: 800,
            imageY: 450,
            monitorLeft: 0,
            monitorTop: 0,
            captureWidth: 3840,
            captureHeight: 2160,
            imageWidth: 1600,
            imageHeight: 900);

        var (imageX, imageY) = ComputerUseCoordinateMapper.PhysicalToImage(
            physicalX,
            physicalY,
            monitorLeft: 0,
            monitorTop: 0,
            captureWidth: 3840,
            captureHeight: 2160,
            imageWidth: 1600,
            imageHeight: 900);

        Assert.Equal(800, imageX);
        Assert.Equal(450, imageY);
    }

    [Fact]
    public void IsImagePointInFrame_RejectsPhysicalSizedCoordinates()
    {
        Assert.True(ComputerUseCoordinateMapper.IsImagePointInFrame(800, 450, 1600, 900));
        Assert.False(ComputerUseCoordinateMapper.IsImagePointInFrame(1920, 1080, 1600, 900));
        Assert.False(ComputerUseCoordinateMapper.IsImagePointInFrame(-1, 10, 1600, 900));
        Assert.False(ComputerUseCoordinateMapper.IsImagePointInFrame(0, 900, 1600, 900));
    }

    [Fact]
    public void PointerTargetPolicy_ImageWinsWhenBothPresent()
    {
        Assert.True(ComputerUsePointerTargetPolicy.PreferImagePoint(hasElementId: true, hasImagePoint: true));
        Assert.False(ComputerUsePointerTargetPolicy.PreferElementClickablePoint(hasElementId: true, hasImagePoint: true));
        Assert.True(ComputerUsePointerTargetPolicy.PreferElementClickablePoint(hasElementId: true, hasImagePoint: false));
        Assert.False(ComputerUsePointerTargetPolicy.PreferImagePoint(hasElementId: true, hasImagePoint: false));
    }

    [Fact]
    public void FromObservation_OmitsCoordinateHint_AndReportsResolvedPoint()
    {
        var observation = new ComputerUseObservation(
            FrameId: "frame-1",
            Screenshot: new ImageAttachment("shot.jpg", "image/jpeg", DataUrl: "data:image/jpeg;base64,AA=="),
            Left: 0,
            Top: 0,
            Width: 1920,
            Height: 1080,
            DpiScale: 1.5,
            CursorX: 10,
            CursorY: 20,
            ForegroundWindowTitle: "App",
            ForegroundProcessName: "app",
            UiTreeJson: "[]",
            ImageWidth: 1600,
            ImageHeight: 900,
            AppliedAction: "click",
            UsedElementId: null,
            ResolvedX: 960,
            ResolvedY: 540,
            ResolvedVia: "image_point");

        var result = ComputerUseToolHelper.FromObservation("ok", observation);
        using var document = JsonDocument.Parse(result.Content!);
        var root = document.RootElement;

        // The 464-character static hint moved to the system prompt; repeating it in every result
        // multiplied it across the whole history.
        Assert.False(root.TryGetProperty("coordinate_hint", out _));
        Assert.Equal("image_point", root.GetProperty("resolved_via").GetString());

        var resolved = root.GetProperty("action").GetProperty("resolved_point");
        Assert.Equal(960, resolved.GetProperty("physical_x").GetInt32());
        Assert.Equal(540, resolved.GetProperty("physical_y").GetInt32());
        Assert.Equal(800, resolved.GetProperty("image_x").GetInt32());
        Assert.Equal(450, resolved.GetProperty("image_y").GetInt32());
    }

    [Fact]
    public void PhysicalRectToImage_MapsScaledBoundsOnNegativeMonitor()
    {
        var bounds = ComputerUseCoordinateMapper.PhysicalRectToImage(
            physicalX: -1728,
            physicalY: 270,
            physicalWidth: 384,
            physicalHeight: 216,
            monitorLeft: -1920,
            monitorTop: 0,
            captureWidth: 1920,
            captureHeight: 1080,
            imageWidth: 1600,
            imageHeight: 900);

        Assert.Equal((160, 225, 320, 180), bounds);
    }

    [Fact]
    public void PhysicalRectToImage_ClipsPartiallyVisibleBounds()
    {
        var bounds = ComputerUseCoordinateMapper.PhysicalRectToImage(
            physicalX: -50,
            physicalY: 900,
            physicalWidth: 200,
            physicalHeight: 300,
            monitorLeft: 0,
            monitorTop: 0,
            captureWidth: 1920,
            captureHeight: 1080,
            imageWidth: 1600,
            imageHeight: 900);

        Assert.Equal((0, 750, 125, 150), bounds);
    }

    [Fact]
    public void PhysicalRectToImage_ReturnsEmptyBoundsOutsideScreenshot()
    {
        var bounds = ComputerUseCoordinateMapper.PhysicalRectToImage(
            physicalX: 2200,
            physicalY: 100,
            physicalWidth: 100,
            physicalHeight: 100,
            monitorLeft: 0,
            monitorTop: 0,
            captureWidth: 1920,
            captureHeight: 1080,
            imageWidth: 1600,
            imageHeight: 900);

        Assert.Equal((1600, 83, 0, 84), bounds);
    }

    [Fact]
    public void FitWithin_DownscalesLongestEdge()
    {
        var (width, height) = ComputerUseScreenshotSizing.FitWithin(3840, 2160);
        Assert.Equal(1600, width);
        Assert.Equal(900, height);
    }

    [Fact]
    public void FitWithin_LeavesSmallImagesUnchanged()
    {
        var (width, height) = ComputerUseScreenshotSizing.FitWithin(1280, 720);
        Assert.Equal(1280, width);
        Assert.Equal(720, height);
    }

    [Fact]
    public void UiNodeFilter_SkipsOffscreenAndEmptyBounds()
    {
        Assert.False(ComputerUseUiNodeFilter.ShouldInclude(
            isRoot: false,
            isOffscreen: true,
            boundsWidth: 40,
            boundsHeight: 20));
        Assert.False(ComputerUseUiNodeFilter.ShouldInclude(
            isRoot: false,
            isOffscreen: false,
            boundsWidth: 0,
            boundsHeight: 10));
        Assert.True(ComputerUseUiNodeFilter.ShouldInclude(
            isRoot: true,
            isOffscreen: true,
            boundsWidth: 0,
            boundsHeight: 0));
        Assert.True(ComputerUseUiNodeFilter.ShouldInclude(
            isRoot: false,
            isOffscreen: false,
            boundsWidth: 40,
            boundsHeight: 20));
    }

    [Fact]
    public void UiNodeFilter_SkipsNodesOutsideMonitor()
    {
        Assert.False(ComputerUseUiNodeFilter.ShouldInclude(
            isRoot: false,
            isOffscreen: false,
            boundsWidth: 50,
            boundsHeight: 50,
            monitorLeft: 0,
            monitorTop: 0,
            monitorWidth: 100,
            monitorHeight: 100,
            boundsLeft: 200,
            boundsTop: 200));
        Assert.True(ComputerUseUiNodeFilter.ShouldInclude(
            isRoot: false,
            isOffscreen: false,
            boundsWidth: 50,
            boundsHeight: 50,
            monitorLeft: 0,
            monitorTop: 0,
            monitorWidth: 100,
            monitorHeight: 100,
            boundsLeft: 80,
            boundsTop: 80));
    }

    [Fact]
    public void FormatError_SerializesComputerUseExceptionCode()
    {
        var json = ComputerUseToolHelper.FormatError(
            new ComputerUseException("stale_frame", "Frame expired."));
        using var document = JsonDocument.Parse(json);
        Assert.Equal("stale_frame", document.RootElement.GetProperty("code").GetString());
        Assert.Equal("Frame expired.", document.RootElement.GetProperty("message").GetString());
        // The default hint names the tool that actually exists since P1 folded the three legacy
        // computer-use tools into `cua`; "call computer_observe" pointed at a removed entry point.
        Assert.Equal(
            "Call cua with method=getState to observe the desktop again.",
            document.RootElement.GetProperty("hint").GetString());
    }

    [Fact]
    public void FormatError_MapsTimeoutToUiaTimeout()
    {
        var json = ComputerUseToolHelper.FormatError(new TimeoutException("slow"));
        using var document = JsonDocument.Parse(json);
        Assert.Equal("uia_timeout", document.RootElement.GetProperty("code").GetString());
    }

    [Fact]
    public void ScreenshotEncoder_ProducesJpegWithinMaxEdge()
    {
        var source = CreateSolidBitmap(2400, 1200, Colors.SteelBlue);
        var encoded = ComputerUseScreenshotEncoder.Encode(source, 2400, 1200);

        Assert.Equal("image/jpeg", encoded.MimeType);
        Assert.Equal(2400, encoded.CaptureWidth);
        Assert.Equal(1200, encoded.CaptureHeight);
        Assert.Equal(1600, encoded.ImageWidth);
        Assert.Equal(800, encoded.ImageHeight);
        Assert.True(encoded.Bytes.Length > 100);
        Assert.Equal(0xFF, encoded.Bytes[0]);
        Assert.Equal(0xD8, encoded.Bytes[1]);
    }

    [Fact]
    public void BrowserScreenshot_ShrinksLongEdgeToJpeg()
    {
        var source = CreateSolidBitmap(2400, 1200, Colors.SteelBlue);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var png = new MemoryStream();
        encoder.Save(png);
        var pngBytes = png.ToArray();

        var shrunk = BrowserScreenshotEncoder.Shrink(pngBytes);

        Assert.Equal("image/jpeg", shrunk.MimeType);
        Assert.Equal(0xFF, shrunk.Bytes[0]);
        Assert.Equal(0xD8, shrunk.Bytes[1]);

        using var jpeg = new MemoryStream(shrunk.Bytes);
        var decoded = BitmapDecoder.Create(jpeg, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoded.Frames[0];
        Assert.Equal(1600, frame.PixelWidth);
        Assert.Equal(800, frame.PixelHeight);
    }

    [Fact]
    public void BrowserScreenshot_FullPageScaleCapsLongestCssEdge()
    {
        Assert.Equal(1, BrowserScreenshotEncoder.FullPageScale(1280, 720));
        Assert.Equal(1600d / 16000d, BrowserScreenshotEncoder.FullPageScale(16000, 8000), precision: 6);
        Assert.Equal(1, BrowserScreenshotEncoder.FullPageScale(0, 900));
    }

    [Fact]
    public void ObserveRequest_DefaultsAreSlim()
    {
        var request = new ComputerUseObserveRequest();
        Assert.Equal(ComputerUseSettingsDefaults.DefaultMaxTreeDepth, request.MaxTreeDepth);
        Assert.Equal(ComputerUseSettingsDefaults.DefaultMaxNodes, request.MaxNodes);
        Assert.True(request.IncludeUiTree);
        // No target means "whatever monitor holds the cursor", the historical behavior.
        Assert.Null(request.MonitorIndex);
        Assert.Null(request.WindowTitle);
    }

    [Fact]
    public void ObserveRequest_CarriesTargetingArguments()
    {
        var request = new ComputerUseObserveRequest(
            IncludeUiTree: false,
            MonitorIndex: 1,
            WindowTitle: "Notepad",
            WindowProcessName: "notepad");
        var target = new ComputerUseObserveTarget(
            request.MonitorIndex,
            request.WindowTitle,
            request.WindowProcessName);

        Assert.Equal(1, target.MonitorIndex);
        Assert.Equal("Notepad", target.WindowTitle);
        Assert.Equal("notepad", target.WindowProcessName);
    }

    [Fact]
    public void DragPath_InterpolatesAndEndsExactly()
    {
        var path = ComputerUseDragPath.Build(0, 0, 100, 50, steps: 4);
        Assert.Equal(4, path.Count);
        Assert.Equal((25, 12), path[0]);
        Assert.Equal((50, 25), path[1]);
        Assert.Equal((75, 38), path[2]);
        Assert.Equal((100, 50), path[^1]);
    }

    [Fact]
    public void DragPath_SamePointReturnsSingleEnd()
    {
        var path = ComputerUseDragPath.Build(10, 20, 10, 20);
        Assert.Equal([(10, 20)], path);
    }

    private static BitmapSource CreateSolidBitmap(int width, int height, Color color)
    {
        var pixels = new byte[width * height * 4];
        for (var i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = color.B;
            pixels[i + 1] = color.G;
            pixels[i + 2] = color.R;
            pixels[i + 3] = color.A;
        }

        var bitmap = BitmapSource.Create(
            width,
            height,
            96,
            96,
            PixelFormats.Bgra32,
            null,
            pixels,
            width * 4);
        bitmap.Freeze();
        return bitmap;
    }
}
