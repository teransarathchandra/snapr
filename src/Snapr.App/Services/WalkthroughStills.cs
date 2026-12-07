using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Snapr.App.Rendering;
using Snapr.Core;
using Snapr.Core.Video;

namespace Snapr.App.Services;

/// <summary>One walkthrough frame: a capture letterboxed onto the 1920x1080 video canvas.</summary>
public static class WalkthroughStills
{
    public static BitmapSource Compose(BitmapSource picture)
    {
        var (w, h) = Walkthrough.Fit(picture.PixelWidth, picture.PixelHeight);
        var background = new SolidColorBrush(Color.FromRgb(0x11, 0x11, 0x13));
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(background, null, new Rect(0, 0, Walkthrough.Width, Walkthrough.Height));
            // A rect of exactly the fitted pixel size, so the source DPI never changes how big the picture is.
            dc.DrawImage(picture, new Rect((Walkthrough.Width - w) / 2, (Walkthrough.Height - h) / 2, w, h));
        }
        RenderOptions.SetBitmapScalingMode(visual, BitmapScalingMode.HighQuality);
        return ImageIo.Rasterize(visual, Walkthrough.Width, Walkthrough.Height);
    }

    public static void Write(string capturePath, string pngPath) =>
        File.WriteAllBytes(pngPath, ImageIo.EncodePng(Compose(CombineService.Flatten(SnaprFile.Load(capturePath)))));
}
