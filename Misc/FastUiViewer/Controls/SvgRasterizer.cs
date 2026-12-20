using System.Xml.Linq;
using SkiaSharp;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>
/// Records the SVG subset the GUI icons use into an <see cref="SKPicture"/>: paths and basic shapes, groups, transforms,
/// clip paths, linear and radial gradients, fills and strokes. Masks are ignored.
/// </summary>
internal sealed class SvgRasterizer
{
    private readonly Dictionary<string, XElement> Definitions = [];

    private record struct Style(string Fill, float FillOpacity, bool EvenOdd, string Stroke, float StrokeOpacity, float StrokeWidth, SKStrokeCap Cap, SKStrokeJoin Join);

    private SvgRasterizer(XElement root)
    {
        foreach (var element in root.Descendants())
        {
            if (element.Attribute("id") is { } id)
            {
                Definitions[id.Value] = element;
            }
        }
    }

    /// <summary>Reads an SVG document and records it at its viewBox size.</summary>
    public static SKPicture Record(Stream stream)
    {
        var root = XDocument.Load(stream).Root!;
        Span<float> viewBox = stackalloc float[4];

        if (ValueParsing.ParseLeadingFloats((string?)root.Attribute("viewBox"), " ,", viewBox) < 4)
        {
            viewBox[2] = ValueParsing.ParseLeadingFloat((string?)root.Attribute("width"));
            viewBox[3] = ValueParsing.ParseLeadingFloat((string?)root.Attribute("height"));
        }

        using var recorder = new SKPictureRecorder();
        var canvas = recorder.BeginRecording(new SKRect(0, 0, viewBox[2], viewBox[3]));
        canvas.Translate(-viewBox[0], -viewBox[1]);

        var style = new Style("black", 1, false, "none", 1, 1, SKStrokeCap.Butt, SKStrokeJoin.Miter);
        new SvgRasterizer(root).DrawChildren(canvas, root, Inherit(root, style));

        return recorder.EndRecording();
    }

    /// <summary>Renders a picture scaled to fit a square of <paramref name="size"/> pixels, as premultiplied RGBA.</summary>
    public static byte[] Rasterize(SKPicture picture, int size)
    {
        var info = new SKImageInfo(size, size, SKColorType.Rgba8888, SKAlphaType.Premul);
        var pixels = new byte[info.BytesSize];

        unsafe
        {
            fixed (byte* data = pixels)
            {
                using var surface = SKSurface.Create(info, (nint)data, info.RowBytes);
                var bounds = picture.CullRect;
                var scale = size / MathF.Max(bounds.Width, bounds.Height);
                surface.Canvas.Scale(scale);
                surface.Canvas.DrawPicture(picture);
                surface.Canvas.Flush();
            }
        }

        return pixels;
    }

    private void DrawChildren(SKCanvas canvas, XElement parent, Style style)
    {
        foreach (var child in parent.Elements())
        {
            Draw(canvas, child, style);
        }
    }

    private void Draw(SKCanvas canvas, XElement element, Style style)
    {
        var name = element.Name.LocalName;
        if (name is not ("g" or "path" or "rect" or "circle" or "ellipse"))
        {
            return;
        }

        style = Inherit(element, style);
        var opacity = ValueParsing.ParseFloat((string?)element.Attribute("opacity"), 1);

        var saveCount = canvas.Save();
        canvas.Concat(ParseTransform((string?)element.Attribute("transform")));

        if (ReferencedDefinition((string?)element.Attribute("clip-path")) is { } clip)
        {
            using var clipPath = BuildClipPath(clip);
            canvas.ClipPath(clipPath, antialias: true);
        }

        if (opacity < 1)
        {
            using var layerPaint = new SKPaint { Color = SKColors.White.WithAlpha((byte)(opacity * 255)) };
            canvas.SaveLayer(layerPaint);
        }

        if (name == "g")
        {
            DrawChildren(canvas, element, style);
        }
        else
        {
            using var path = BuildShape(element);
            path.FillType = style.EvenOdd ? SKPathFillType.EvenOdd : SKPathFillType.Winding;
            DrawShape(canvas, path, style);
        }

        canvas.RestoreToCount(saveCount);
    }

    private static Style Inherit(XElement element, Style style)
    {
        string? Get(string name) => (string?)element.Attribute(name);

        style.Fill = Get("fill") ?? style.Fill;
        style.Stroke = Get("stroke") ?? style.Stroke;
        style.FillOpacity = ValueParsing.ParseFloat(Get("fill-opacity"), style.FillOpacity);
        style.StrokeOpacity = ValueParsing.ParseFloat(Get("stroke-opacity"), style.StrokeOpacity);
        style.StrokeWidth = ValueParsing.ParseFloat(Get("stroke-width"), style.StrokeWidth);

        if (Get("fill-rule") is { } rule)
        {
            style.EvenOdd = rule == "evenodd";
        }

        style.Cap = Get("stroke-linecap") switch
        {
            "round" => SKStrokeCap.Round,
            "square" => SKStrokeCap.Square,
            "butt" => SKStrokeCap.Butt,
            _ => style.Cap,
        };

        style.Join = Get("stroke-linejoin") switch
        {
            "round" => SKStrokeJoin.Round,
            "bevel" => SKStrokeJoin.Bevel,
            "miter" => SKStrokeJoin.Miter,
            _ => style.Join,
        };

        return style;
    }

    private void DrawShape(SKCanvas canvas, SKPath path, Style style)
    {
        using var paint = new SKPaint { IsAntialias = true };

        if (ApplyPaint(paint, style.Fill, style.FillOpacity))
        {
            paint.Style = SKPaintStyle.Fill;
            canvas.DrawPath(path, paint);
        }

        if (ApplyPaint(paint, style.Stroke, style.StrokeOpacity))
        {
            paint.Style = SKPaintStyle.Stroke;
            paint.StrokeWidth = style.StrokeWidth;
            paint.StrokeCap = style.Cap;
            paint.StrokeJoin = style.Join;
            canvas.DrawPath(path, paint);
        }
    }

    /// <summary>Sets the paint to a colour or gradient, returns false for "none".</summary>
    private bool ApplyPaint(SKPaint paint, string value, float opacity)
    {
        paint.Shader?.Dispose();
        paint.Shader = null;

        if (value == "none")
        {
            return false;
        }

        if (ReferencedDefinition(value) is { } gradient)
        {
            paint.Color = SKColors.White.WithAlpha((byte)(opacity * 255));
            paint.Shader = CreateGradient(gradient);
            return paint.Shader != null;
        }

        var color = ParseColor(value);
        paint.Color = color.WithAlpha((byte)(color.Alpha * opacity));
        return true;
    }

    private static SKShader? CreateGradient(XElement gradient)
    {
        var stops = gradient.Elements().Where(static stop => stop.Name.LocalName == "stop").ToList();
        var colors = new SKColor[stops.Count];
        var offsets = new float[stops.Count];

        for (var i = 0; i < stops.Count; i++)
        {
            var color = ParseColor((string?)stops[i].Attribute("stop-color") ?? "black");
            var opacity = ValueParsing.ParseFloat((string?)stops[i].Attribute("stop-opacity"), 1);
            colors[i] = color.WithAlpha((byte)(color.Alpha * opacity));
            offsets[i] = ValueParsing.ParseFloat((string?)stops[i].Attribute("offset"));
        }

        float Get(string name) => ValueParsing.ParseFloat((string?)gradient.Attribute(name));
        var matrix = ParseTransform((string?)gradient.Attribute("gradientTransform"));

        return gradient.Name.LocalName switch
        {
            "linearGradient" => SKShader.CreateLinearGradient(new SKPoint(Get("x1"), Get("y1")), new SKPoint(Get("x2"), Get("y2")), colors, offsets, SKShaderTileMode.Clamp, matrix),
            "radialGradient" => SKShader.CreateRadialGradient(new SKPoint(Get("cx"), Get("cy")), Get("r"), colors, offsets, SKShaderTileMode.Clamp, matrix),
            _ => null,
        };
    }

    private static SKPath BuildClipPath(XElement clip)
    {
        using var builder = new SKPathBuilder();

        foreach (var child in clip.Elements())
        {
            using var shape = BuildShape(child);
            var transform = ParseTransform((string?)child.Attribute("transform"));
            builder.AddPath(shape, in transform, SKPathAddMode.Append);
        }

        return builder.Detach();
    }

    private static SKPath BuildShape(XElement element)
    {
        float Get(string name) => ValueParsing.ParseFloat((string?)element.Attribute(name));

        if (element.Name.LocalName == "path")
        {
            return SKPath.ParseSvgPathData((string?)element.Attribute("d")) ?? new SKPath();
        }

        using var builder = new SKPathBuilder();

        switch (element.Name.LocalName)
        {
            case "rect":
                var rx = Get("rx");
                var ry = element.Attribute("ry") != null ? Get("ry") : rx;
                builder.AddRoundRect(SKRect.Create(Get("x"), Get("y"), Get("width"), Get("height")), rx, ry, SKPathDirection.Clockwise);
                break;
            case "circle":
                builder.AddCircle(Get("cx"), Get("cy"), Get("r"), SKPathDirection.Clockwise);
                break;
            case "ellipse":
                builder.AddOval(SKRect.Create(Get("cx") - Get("rx"), Get("cy") - Get("ry"), Get("rx") * 2, Get("ry") * 2), SKPathDirection.Clockwise);
                break;
        }

        return builder.Detach();
    }

    /// <summary>Resolves "url(#id)" to its element.</summary>
    private XElement? ReferencedDefinition(string? value)
    {
        if (value == null || !value.StartsWith("url(#", StringComparison.Ordinal))
        {
            return null;
        }

        return Definitions.GetValueOrDefault(value[5..^1]);
    }

    private static SKColor ParseColor(string value) => value switch
    {
        "white" => SKColors.White,
        "black" => SKColors.Black,
        _ => SKColor.TryParse(value, out var color) ? color : SKColors.Black,
    };

    private static SKMatrix ParseTransform(string? value)
    {
        var matrix = SKMatrix.Identity;
        if (value == null)
        {
            return matrix;
        }

        Span<float> args = stackalloc float[6];
        var text = value.AsSpan();

        while (text.IndexOf('(') is var open and >= 0)
        {
            var close = text.IndexOf(')');
            var name = text[..open].Trim(" ,");
            var count = ValueParsing.ParseLeadingFloats(text[(open + 1)..close], " ,", args);
            text = text[(close + 1)..];

            var step = name switch
            {
                "translate" => SKMatrix.CreateTranslation(args[0], args[1]),
                "scale" when count == 1 => SKMatrix.CreateScale(args[0], args[0]),
                "scale" => SKMatrix.CreateScale(args[0], args[1]),
                "rotate" => SKMatrix.CreateRotationDegrees(args[0], args[1], args[2]),
                "matrix" => new SKMatrix(args[0], args[2], args[4], args[1], args[3], args[5], 0, 0, 1),
                _ => SKMatrix.Identity,
            };

            matrix = matrix.PreConcat(step);
        }

        return matrix;
    }
}
