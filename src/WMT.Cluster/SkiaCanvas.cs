using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using WMT.Core.Diagnostics;

namespace WMT.Cluster;

/// <summary>
/// Skia surface hosted as an Avalonia image. Drawing into a bitmap and blitting it
/// keeps the cluster inside this control so it cannot paint over the nav bar.
/// Paint failures are logged and swallowed so a bad frame cannot kill the process.
/// </summary>
public sealed class SkiaCanvas : Control
{
    public Action<SKCanvas, int, int>? Paint { get; set; }
    WriteableBitmap? _bmp;

    public override void Render(DrawingContext context)
    {
        int w = Math.Max(1, (int)Bounds.Width), h = Math.Max(1, (int)Bounds.Height);
        if (Paint == null || w < 2 || h < 2) return;
        try
        {
            var info = new SKImageInfo(w, h, SKColorType.Bgra8888, SKAlphaType.Premul);
            using var sk = new SKBitmap(info);
            using (var canvas = new SKCanvas(sk))
            {
                int save = canvas.Save();
                try { Paint(canvas, w, h); }
                finally { canvas.RestoreToCount(save); }
            }

            if (_bmp == null || _bmp.PixelSize.Width != w || _bmp.PixelSize.Height != h)
            {
                // Do not Dispose the previous bitmap here: the Windows compositor may still be blitting it.
                _bmp = new WriteableBitmap(new PixelSize(w, h), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
            }

            using (var fb = _bmp.Lock())
            {
                var src = sk.GetPixelSpan();
                int srcStride = sk.RowBytes, dstStride = fb.RowBytes, row = Math.Min(srcStride, dstStride);
                int rows = Math.Min(h, Math.Min(sk.Height, fb.Size.Height));
                for (int y = 0; y < rows; y++)
                {
                    int srcOff = y * srcStride;
                    if (srcOff + row > src.Length) break;
                    Marshal.Copy(src.Slice(srcOff, row).ToArray(), 0, fb.Address + y * dstStride, row);
                }
            }
            context.DrawImage(_bmp, new Rect(0, 0, w, h));
        }
        catch (Exception ex)
        {
            CrashLog.Write("SkiaCanvas.Render", ex);
        }
    }
}
