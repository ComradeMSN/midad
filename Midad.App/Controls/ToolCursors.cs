using Avalonia;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Midad.Models;

namespace Midad.Controls;

/// <summary>
/// Paint.NET-style tool cursors: a precise crosshair (the hotspot) with the tool's own
/// vector icon beside it, outlined in white so it shows on any map colour.
/// Built once per tool and screen scale from the icons in Models/Icons.cs.
/// </summary>
public static class ToolCursors
{
    private static readonly Dictionary<(ToolKind, double, bool), Cursor> Cache = new();

    /// <summary>iconOnly: no crosshair (Brush / Eraser, whose size outline the canvas draws).</summary>
    public static Cursor For(ToolKind kind, double scale, bool iconOnly = false)
    {
        scale = Math.Clamp(Math.Round(scale * 4) / 4, 1, 3);
        if (Cache.TryGetValue((kind, scale, iconOnly), out var c)) return c;
        c = Build(IconFor(kind), scale, iconOnly);
        Cache[(kind, scale, iconOnly)] = c;
        return c;
    }

    private static Geometry IconFor(ToolKind kind) => kind switch
    {
        ToolKind.Brush => Icons.Brush,
        ToolKind.Eraser => Icons.Eraser,
        ToolKind.Bucket => Icons.Bucket,
        ToolKind.Wand => Icons.Wand,
        ToolKind.Lasso => Icons.Lasso,
        ToolKind.Picker => Icons.Picker,
        ToolKind.Line => Icons.Curve,
        ToolKind.Move => Icons.Move,
        ToolKind.Text => Icons.Text,
        _ => Icons.Flag,
    };

    private static Cursor Build(Geometry icon, double scale, bool iconOnly)
    {
        const int logical = 32;
        const double hot = 6.5; // crosshair centre, in logical pixels
        var px = (int)Math.Ceiling(logical * scale);
        var bmp = new RenderTargetBitmap(new PixelSize(px, px), new Vector(96, 96));
        using (var ctx = bmp.CreateDrawingContext())
        using (ctx.PushTransform(Matrix.CreateScale(scale, scale)))
        {
            var halo = new Pen(Brushes.White, 3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);
            var ink = new Pen(Brushes.Black, 1, lineCap: PenLineCap.Flat);
            var iconInk = new Pen(Brushes.Black, 1.3, lineCap: PenLineCap.Round, lineJoin: PenLineJoin.Round);

            // Crosshair with an open centre so the exact pixel stays visible.
            foreach (var pen in iconOnly ? [] : new[] { halo, ink })
            {
                ctx.DrawLine(pen, new Point(hot, 0.5), new Point(hot, hot - 2));
                ctx.DrawLine(pen, new Point(hot, hot + 2), new Point(hot, 12.5));
                ctx.DrawLine(pen, new Point(0.5, hot), new Point(hot - 2, hot));
                ctx.DrawLine(pen, new Point(hot + 2, hot), new Point(12.5, hot));
            }

            // Tool icon below-right of the crosshair.
            using (ctx.PushTransform(Matrix.CreateTranslation(13, 13)))
            {
                ctx.DrawGeometry(null, halo, icon);
                ctx.DrawGeometry(null, iconInk, icon);
            }
        }
        var hs = (int)Math.Floor(hot * scale);
        return new Cursor(bmp, new PixelPoint(hs, hs));
    }
}
