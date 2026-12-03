using ModelContextProtocol;
using SkiaSharp;

namespace SpeciesNetMcp;

/// <summary>Draws detection boxes and captions onto a photo, returned as JPEG.</summary>
internal static class BoxPainter
{
    // Long side of the output; keeps the image small enough for chat clients.
    private const int MaxSide = 1024;

    // ponytail: ignores EXIF orientation (camera traps don't rotate); add it if phone photos come out sideways.
    public static byte[] Draw(string path, IReadOnlyList<Box> boxes)
    {
        using var image = SKImage.FromEncodedData(path) ?? throw new McpException($"Cannot decode image: {path}");
        var scale = Math.Min(1f, (float)MaxSide / Math.Max(image.Width, image.Height));
        int w = (int)(image.Width * scale), h = (int)(image.Height * scale);

        using var surface = SKSurface.Create(new SKImageInfo(w, h));
        var canvas = surface.Canvas;
        canvas.DrawImage(image, new SKRect(0, 0, w, h), new SKSamplingOptions(SKFilterMode.Linear, SKMipmapMode.Linear));

        var stroke = Math.Max(2f, w / 400f);
        using var font = new SKFont(SKTypeface.Default, Math.Max(14f, w / 60f));
        using var paint = new SKPaint { IsAntialias = true };

        // Least confident first, so the most confident box and caption end up on top.
        foreach (var b in boxes.OrderBy(b => b.Confidence))
        {
            var rect = SKRect.Create(b.X * w, b.Y * h, b.Width * w, b.Height * h);
            paint.Color = b.Label switch
            {
                "animal" => new SKColor(0x16, 0xA3, 0x4A),
                "human" => new SKColor(0xDC, 0x26, 0x26),
                _ => new SKColor(0x25, 0x63, 0xEB),
            };
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = stroke;
            canvas.DrawRect(rect, paint);

            var caption = $"{b.CommonName ?? b.Label} {b.Confidence * 100:0}%";
            var labelWidth = font.MeasureText(caption) + 8;
            var labelHeight = font.Size + 6;
            // Caption sits above the box (inside it when the box touches the top edge), pushed back in from the right edge.
            var top = rect.Top >= labelHeight ? rect.Top - labelHeight : rect.Top;
            var left = Math.Max(0, Math.Min(rect.Left - stroke / 2, w - labelWidth));
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawRect(SKRect.Create(left, top, labelWidth, labelHeight), paint);
            paint.Color = SKColors.White;
            canvas.DrawText(caption, left + 4, top + font.Size, SKTextAlign.Left, font, paint);
        }

        using var snapshot = surface.Snapshot();
        using var jpeg = snapshot.Encode(SKEncodedImageFormat.Jpeg, 85);
        return jpeg.ToArray();
    }
}
