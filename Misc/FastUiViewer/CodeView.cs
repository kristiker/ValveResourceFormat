using System.Globalization;
using System.Text;

namespace FastUi;

/// <summary>Lines shown by a <see cref="CodeView"/>.</summary>
internal interface ILineSource
{
    int LineCount { get; }

    /// <summary>Characters in the longest line, for the horizontal scroll range.</summary>
    int LongestLine { get; }

    /// <summary>Line <paramref name="index"/>, either a slice of stored text or written into <paramref name="scratch"/>.</summary>
    ReadOnlySpan<char> GetLine(int index, Span<char> scratch);
}

/// <summary>Lines of a string, with tabs expanded so columns line up in a monospace font.</summary>
internal sealed class TextLines : ILineSource
{
    private const int TabWidth = 4;

    private readonly string Text;
    private readonly int[] LineStarts;

    public TextLines(string text)
    {
        Text = text.Contains('\t', StringComparison.Ordinal) ? text.Replace("\t", new string(' ', TabWidth), StringComparison.Ordinal) : text;
        var starts = new List<int> { 0 };

        for (var i = 0; i < Text.Length; i++)
        {
            if (Text[i] == '\n')
            {
                LongestLine = Math.Max(LongestLine, i - starts[^1]);
                starts.Add(i + 1);
            }
        }

        LongestLine = Math.Max(LongestLine, Text.Length - starts[^1]);
        LineStarts = [.. starts];
    }

    public int LineCount => LineStarts.Length;

    public int LongestLine { get; }

    public ReadOnlySpan<char> GetLine(int index, Span<char> scratch)
    {
        var start = LineStarts[index];
        var end = index + 1 < LineStarts.Length ? LineStarts[index + 1] - 1 : Text.Length;

        if (end > start && Text[end - 1] == '\r')
        {
            end--;
        }

        return Text.AsSpan(start, Math.Max(0, end - start));
    }
}

/// <summary>Hex dump of bytes, sixteen to a line with offsets and printable characters, formatted as lines are drawn.</summary>
internal sealed class HexLines(byte[] bytes) : ILineSource
{
    private const int BytesPerLine = 16;

    // Offset, two spaces, 16 hex pairs with spaces, an extra space, then the characters
    private const int LineLength = 8 + 2 + (BytesPerLine * 3) + 1 + BytesPerLine;

    public int LineCount => Math.Max(1, (bytes.Length + BytesPerLine - 1) / BytesPerLine);

    public int LongestLine => LineLength;

    public ReadOnlySpan<char> GetLine(int index, Span<char> scratch)
    {
        var offset = index * BytesPerLine;
        var count = Math.Min(BytesPerLine, bytes.Length - offset);
        var line = scratch[..LineLength];
        line.Fill(' ');
        offset.TryFormat(line, out _, "X8", CultureInfo.InvariantCulture);

        for (var i = 0; i < count; i++)
        {
            var value = bytes[offset + i];
            value.TryFormat(line[(10 + (i * 3))..], out _, "X2", CultureInfo.InvariantCulture);
            line[10 + (BytesPerLine * 3) + 1 + i] = value is >= 32 and < 127 ? (char)value : '.';
        }

        return line;
    }
}

/// <summary>
/// Read-only text with line numbers, drawn straight from spans of the text so only visible lines cost anything.
/// Drag selects, Ctrl+A selects everything, Ctrl+C copies the selection, and Shift+wheel scrolls sideways.
/// </summary>
internal sealed class CodeView
{
    private const float GutterPadding = 12;
    private const float TextPadding = 8;

    /// <summary>Font for all code views, set by <see cref="SetFontSize"/>.</summary>
    public static Font Font { get; private set; } = null!;

    /// <summary>Sets the font from a point size, at 96 pixels per inch times the display scale.</summary>
    public static void SetFontSize(int pointSize, float scale, GlyphAtlas atlas)
    {
        var pixels = (int)MathF.Round(pointSize * 96f / 72f * scale);
        Font = new Font(FastUi.Font.FindMonospaceFont(), pixels, atlas);
    }

    private readonly ILineSource Lines;
    private readonly int Digits;
    private readonly Action<RectI, DrawList> DrawLines;
    private readonly char[] Scratch = new char[256];

    // Selection as (line, column) pairs, Anchor where the drag started
    private (int Line, int Column) Anchor;
    private (int Line, int Column) Head;
    private bool Selecting;

    private float ScrollX;
    private RectI ViewRect;
    private float GutterWidth;
    private float PaddingPixels;
    private float GutterPaddingPixels;

    public CodeView(string text) : this(new TextLines(text))
    {
    }

    public CodeView(ILineSource lines)
    {
        Lines = lines;
        Digits = lines.LineCount.ToString(CultureInfo.InvariantCulture).Length;
        DrawLines = Draw;
    }

    private int LineCount => Lines.LineCount;

    private ReadOnlySpan<char> Line(int index) => Lines.GetLine(index, Scratch);

    public void Build(Ui ui)
    {
        var lineHeight = Font.LineHeight / ui.Scale;
        GutterWidth = (Font.Measure("0") * Digits) + ui.Px(GutterPadding * 2);
        PaddingPixels = ui.Px(TextPadding);
        GutterPaddingPixels = ui.Px(GutterPadding);

        var scroll = ui.Node().Expand().ScrollY().Clip().Background(Theme.AppMiddle);
        ViewRect = scroll.Rect;
        HandleInput(ui, scroll);

        using var scope = scroll.Enter();
        ui.Node(Size.Expand(), LineCount * lineHeight + (TextPadding * 2)).OnDraw(DrawLines);
    }

    private void HandleInput(Ui ui, Node scroll)
    {
        var input = ui.Input;

        if (scroll.OnHover() && input.Shift && input.WheelY != 0)
        {
            var charWidth = Font.Measure("0");
            var maxScroll = Math.Max(0, (Lines.LongestLine * charWidth) + GutterWidth + (PaddingPixels * 2) - ViewRect.Width);
            ScrollX = Math.Clamp(ScrollX - (input.WheelY * ui.Px(60)), 0, maxScroll);
            input.WheelY = 0;
        }

        if (scroll.OnDrag(out _))
        {
            var position = PositionAt(input.MouseX, input.MouseY, scroll.ScrollOffset);

            if (!Selecting)
            {
                Selecting = true;
                Anchor = position;
            }

            Head = position;
            ui.RequestFrame();
        }
        else
        {
            Selecting = false;
        }

        scroll.Cursor(UiCursor.Text);

        if (ui.TextFocused)
        {
            return;
        }

        if (input.CtrlPressed(UiKey.A))
        {
            Anchor = (0, 0);
            Head = (LineCount - 1, Line(LineCount - 1).Length);
        }

        if (input.CtrlPressed(UiKey.C) && Anchor != Head)
        {
            ui.Window.SetClipboard(SelectedText());
        }
    }

    private (int Line, int Column) PositionAt(float x, float y, float scrollY)
    {
        var line = (int)((y - ViewRect.Y + scrollY - PaddingPixels) / Font.LineHeight);
        line = Math.Clamp(line, 0, LineCount - 1);
        var column = (int)MathF.Round((x - ViewRect.X - GutterWidth - PaddingPixels + ScrollX) / Font.Measure("0"));
        return (line, Math.Clamp(column, 0, Line(line).Length));
    }

    private ((int Line, int Column) Start, (int Line, int Column) End) Selection()
    {
        if (Anchor.Line < Head.Line || (Anchor.Line == Head.Line && Anchor.Column <= Head.Column))
        {
            return (Anchor, Head);
        }

        return (Head, Anchor);
    }

    private string SelectedText()
    {
        var (start, end) = Selection();
        var builder = new StringBuilder();

        for (var i = start.Line; i <= end.Line; i++)
        {
            var line = Line(i);
            var from = i == start.Line ? Math.Min(start.Column, line.Length) : 0;
            var to = i == end.Line ? Math.Min(end.Column, line.Length) : line.Length;
            builder.Append(line[from..to]);

            if (i != end.Line)
            {
                builder.Append(Environment.NewLine);
            }
        }

        return builder.ToString();
    }

    private void Draw(RectI rect, DrawList list)
    {
        var lineHeight = Font.LineHeight;
        var padding = PaddingPixels;
        var charWidth = Font.Measure("0");
        var textLeft = rect.X + GutterWidth + padding - ScrollX;
        var first = Math.Max(0, (int)((ViewRect.Y - rect.Y - padding) / lineHeight));
        var last = Math.Min(LineCount, first + (int)(ViewRect.Height / lineHeight) + 2);
        var textWidth = ViewRect.Right - (rect.X + GutterWidth);
        var (start, end) = Selection();
        Span<char> number = stackalloc char[12];

        list.Rect(rect.X, ViewRect.Y, GutterWidth, ViewRect.Height, Theme.AppSoft);

        for (var i = first; i < last; i++)
        {
            var y = rect.Y + padding + (i * lineHeight);
            var line = Line(i);

            if (i >= start.Line && i <= end.Line && Anchor != Head)
            {
                var from = i == start.Line ? start.Column : 0;
                var to = i == end.Line ? end.Column : line.Length + 1;
                var x = Math.Max(textLeft + (from * charWidth), rect.X + GutterWidth);
                list.Rect(x, y, textLeft + (to * charWidth) - x, lineHeight, Rgba.WithAlpha(Theme.Accent, 0.4f));
            }

            (i + 1).TryFormat(number, out var written, default, CultureInfo.InvariantCulture);
            var numberWidth = Font.Measure(number[..written]);
            list.Text(Font, number[..written], rect.X + GutterWidth - GutterPaddingPixels - numberWidth, y, Theme.ContrastSoft);

            // Skip whole characters left of the view so the clip only trims the last one
            var skipped = Math.Min(line.Length, (int)(ScrollX / charWidth));
            var x0 = textLeft + (skipped * charWidth);
            list.Text(Font, line[skipped..], x0, y, Theme.Contrast, textWidth - (x0 - (rect.X + GutterWidth)));
        }
    }
}
