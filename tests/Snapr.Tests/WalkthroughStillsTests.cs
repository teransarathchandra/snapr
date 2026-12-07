using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Snapr.App.Services;

namespace Snapr.Tests;

public class WalkthroughStillsTests
{
    const uint Red = 0xFFFF0000, Green = 0xFF00FF00, Blue = 0xFF0000FF, Back = 0xFF111113;

    static BitmapSource Solid(int w, int h, uint argb, double dpi = 96)
    {
        var b = BitmapSource.Create(w, h, dpi, dpi, PixelFormats.Bgra32, null, Enumerable.Repeat(argb, w * h).ToArray(), w * 4);
        b.Freeze();
        return b;
    }

    static uint Px(BitmapSource s, int x, int y)
    {
        var p = new uint[1];
        new FormatConvertedBitmap(s, PixelFormats.Bgra32, null, 0).CopyPixels(new Int32Rect(x, y, 1, 1), p, 4, 0);
        return p[0];
    }

    [Fact]
    public void Compose_letterboxes_a_wide_picture() => Sta.Run(() =>
    {
        var r = WalkthroughStills.Compose(Solid(3840, 1080, Red));
        Assert.Equal((1920, 1080), (r.PixelWidth, r.PixelHeight));
        Assert.Equal(Red, Px(r, 960, 540));
        Assert.Equal(Back, Px(r, 960, 100));
    });

    [Fact]
    public void Compose_keeps_small_pictures_at_their_pixel_size() => Sta.Run(() =>
    {
        var r = WalkthroughStills.Compose(Solid(400, 300, Blue, 192));
        Assert.Equal((1920, 1080), (r.PixelWidth, r.PixelHeight));
        Assert.Equal(96, r.DpiX);
        Assert.Equal(Blue, Px(r, 960, 540));
        Assert.Equal(Back, Px(r, 759, 540));
        Assert.Equal(Blue, Px(r, 760, 540));
        Assert.Equal(Blue, Px(r, 1159, 540));
        Assert.Equal(Back, Px(r, 1160, 540));
    });

    [Fact]
    public void Compose_fits_a_tall_capture() => Sta.Run(() =>
    {
        var r = WalkthroughStills.Compose(Solid(1400, 9000, Green));
        Assert.Equal(Green, Px(r, 960, 540));
        Assert.Equal(Back, Px(r, 875, 540));
    });
}
