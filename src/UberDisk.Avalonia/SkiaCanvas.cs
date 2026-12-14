using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Platform;
using SkiaSharp;
using UberDisk.Render;

namespace UberDisk.Avalonia;

/// <summary>
/// Minimal Avalonia host for SkiaSharp drawing: renders into a WriteableBitmap at device pixels (so it's crisp
/// on high-DPI screens) and shows it. Same contract as the WPF app's SkiaCanvas.
/// </summary>
public abstract class SkiaCanvas : Control
{
    private WriteableBitmap? _bitmap;

    /// <summary>Draw here. The canvas is in device pixels; <paramref name="scale"/> converts DIPs to pixels.</summary>
    protected abstract void OnPaint(SKCanvas canvas, SKImageInfo info, float scale);

    public override void Render(DrawingContext context)
    {
        double w = Bounds.Width, h = Bounds.Height;
        if (w <= 0 || h <= 0) return;

        double scale = TopLevel.GetTopLevel(this)?.RenderScaling ?? 1;
        int pw = Math.Max(1, (int)Math.Round(w * scale));
        int ph = Math.Max(1, (int)Math.Round(h * scale));

        if (_bitmap == null || _bitmap.PixelSize.Width != pw || _bitmap.PixelSize.Height != ph)
        {
            _bitmap?.Dispose();
            // 96 dpi, so its size in DIPs equals its pixel size; DrawImage below maps it onto the control.
            _bitmap = new WriteableBitmap(new PixelSize(pw, ph), new Vector(96, 96), PixelFormat.Bgra8888, AlphaFormat.Premul);
        }

        var info = new SKImageInfo(pw, ph, SKColorType.Bgra8888, SKAlphaType.Premul);
        using (var fb = _bitmap.Lock())
        {
            // On several cores when the window is big (see TiledRaster).
            TiledRaster.Draw(fb.Address, fb.RowBytes, pw, ph, canvas => OnPaint(canvas, info, (float)scale));
        }
        context.DrawImage(_bitmap, new Rect(0, 0, pw, ph), new Rect(0, 0, w, h));
    }

    protected override void OnPropertyChanged(AvaloniaPropertyChangedEventArgs change)
    {
        base.OnPropertyChanged(change);
        if (change.Property == BoundsProperty) InvalidateVisual();
    }

    private TopLevel? _topLevel;

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _topLevel = TopLevel.GetTopLevel(this);
        if (_topLevel != null) _topLevel.ScalingChanged += OnScalingChanged;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnDetachedFromVisualTree(e);
        if (_topLevel != null) _topLevel.ScalingChanged -= OnScalingChanged;
        _topLevel = null;
    }

    private void OnScalingChanged(object? sender, EventArgs e) => InvalidateVisual();
}
