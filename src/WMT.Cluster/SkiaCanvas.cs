using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;

namespace WMT.Cluster;

/// <summary>
/// Skia surface hosted as an Avalonia image. Drawing into a bitmap and blitting it
/// keeps the cluster inside this control so it cannot paint over the nav bar.
/// </summary>
public sealed class SkiaCanvas : Control
{
    public Action<SKCanvas, int, int>? Paint { get; set; }
    WriteableBitmap? _bmp;

    public override void Render(DrawingContext context)
    {
        int w = Math.Max(1, (int)Bounds.Width), h = Math.Max(1, (int)Bounds.Height);
        if (Paint == null || w < 2 || h < 2) return;
        var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var sk = new SKBitmap(info);
        using (var canvas = new SKCanvas(sk)) Paint(canvas, w, h);

        if (_bmp == null || _bmp.PixelSize.Width != w || _bmp.PixelSize.Height != h)
            _bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);

        using (var fb = _bmp.Lock())
        {
            var src = sk.GetPixelSpan();
            int srcStride = sk.RowBytes, dstStride = fb.RowBytes, row = Math.Min(srcStride, dstStride);
            for (int y = 0; y < h; y++)
                Marshal.Copy(src.Slice(y * srcStride, row).ToArray(), 0, fb.Address + y * dstStride, row);
        }
        context.DrawImage(_bmp, new Rect(0, 0, w, h));
    }
}
