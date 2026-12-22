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
/// Drag selects, Ctrl+A selects everything, Ctrl+C copies the selection, Shift+wheel scrolls sideways and Ctrl+F finds text.
/// Text is coloured like Source 2 Viewer's KeyValues highlighting.
/// </summary>
internal sealed class CodeView
{
    private const float GutterPadding = 12;
    private const float TextPadding = 8;
    private const float FindBarHeight = 34;
    private const float FoldColumn = 14;

    // Light theme colours of the VS Code Light+ palette
    private static uint StringColor => Theme.IsLight ? Rgba.Hex(0xA31515) : Rgba.Hex(0x00BFFF);
    private static uint NumberColor => Theme.IsLight ? Rgba.Hex(0x098658) : Rgba.Hex(0x9370DB);
    private static uint CommentColor => Theme.IsLight ? Rgba.Hex(0x008000) : Rgba.Hex(0x9ACD32);
    private static uint KeywordColor => Theme.IsLight ? Rgba.Hex(0x0000FF) : Rgba.Hex(0x6495ED);

    /// <summary>Font for all code views, set by <see cref="SetFontSize"/>.</summary>
    public static Font Font { get; private set; } = null!;

    /// <summary>Sets the font from a point size, at 96 pixels per inch times the display scale.</summary>
    public static void SetFontSize(int pointSize, float scale, GlyphAtlas atlas)
    {
        var pixels = (int)MathF.Round(pointSize * 96f / 72f * scale);
        Font = new Font(SystemFonts.Find(FontStyle.Monospace), pixels, atlas);
    }

    private readonly ILineSource Lines;
    private readonly int Digits;
    private readonly Action<RectI, DrawList> DrawLines;
    private readonly char[] Scratch = new char[256];
    private readonly bool Highlight;

    // Find bar state; matches are (line, column) starts of FindText, rescanned when it changes
    private bool FindOpen;
    private bool FocusFind;
    private string FindText = string.Empty;
    private string MatchedText = string.Empty;
    private readonly List<(int Line, int Column)> Matches = [];
    private int CurrentMatch = -1;
    private bool RevealMatch;
    private string MatchCountText = string.Empty;

    // Selection as (line, column) pairs, Anchor where the drag started
    private (int Line, int Column) Anchor;
    private (int Line, int Column) Head;
    private bool Selecting;

    private float ScrollX;
    private RectI ViewRect;
    private float GutterWidth;
    private float PaddingPixels;
    private float GutterPaddingPixels;
    private float FoldColumnPixels;

    // Last line of the bracket block that starts on each line, or -1; null for text without highlighting
    private readonly int[]? FoldEnd;
    private readonly bool[]? Collapsed;

    // Line shown on each row while any block is collapsed, else null for one row per line
    private int[]? Rows;
    private bool PressedFold;

    public CodeView(string text) : this(new TextLines(text))
    {
    }

    public CodeView(ILineSource lines)
    {
        Lines = lines;
        Highlight = lines is TextLines;
        Digits = lines.LineCount.ToString(CultureInfo.InvariantCulture).Length;
        DrawLines = Draw;

        if (Highlight)
        {
            FoldEnd = FindFolds();
            Collapsed = new bool[lines.LineCount];
        }
    }

    /// <summary>Pairs the brackets outside strings and comments, keeping blocks that span more than two lines.</summary>
    private int[] FindFolds()
    {
        var ends = new int[LineCount];
        Array.Fill(ends, -1);
        var open = new Stack<int>();

        // Inside a KV3 multi-line string, which spans lines between triple quotes
        var inMultiline = false;

        for (var i = 0; i < LineCount; i++)
        {
            var line = Line(i);
            var inString = false;

            for (var c = 0; c < line.Length; c++)
            {
                var ch = line[c];

                if (!inString && line[c..].StartsWith("\"\"\""))
                {
                    inMultiline = !inMultiline;
                    c += 2;
                    continue;
                }

                if (inMultiline)
                {
                    continue;
                }

                if (inString)
                {
                    if (ch == '\\')
                    {
                        c++;
                    }
                    else if (ch == '"')
                    {
                        inString = false;
                    }

                    continue;
                }

                if (ch == '/' && c + 1 < line.Length && line[c + 1] == '/')
                {
                    break;
                }

                if (ch == '"')
                {
                    inString = true;
                }
                else if (ch is '{' or '[')
                {
                    open.Push(i);
                }
                else if (ch is '}' or ']' && open.TryPop(out var start) && i - start >= 2)
                {
                    ends[start] = Math.Max(ends[start], i);
                }
            }
        }

        return ends;
    }

    private int RowCount => Rows?.Length ?? LineCount;

    private int LineAt(int row) => Rows?[row] ?? row;

    /// <summary>The row showing a line, or the row of the collapsed block hiding it.</summary>
    private int RowOf(int line)
    {
        if (Rows == null)
        {
            return line;
        }

        var row = Array.BinarySearch(Rows, line);
        return row >= 0 ? row : ~row - 1;
    }

    private void ToggleFold(int line)
    {
        Collapsed![line] = !Collapsed[line];
        RebuildRows();
    }

    /// <summary>Expands the collapsed blocks that hide a line.</summary>
    private void Unfold(int line)
    {
        if (Rows == null)
        {
            return;
        }

        for (var i = 0; i < line; i++)
        {
            if (Collapsed![i] && FoldEnd![i] > line)
            {
                Collapsed[i] = false;
            }
        }

        RebuildRows();
    }

    /// <summary>Lists the shown lines: a collapsed block keeps its first and last line.</summary>
    private void RebuildRows()
    {
        if (Array.IndexOf(Collapsed!, true) < 0)
        {
            Rows = null;
            return;
        }

        var rows = new List<int>();

        for (var i = 0; i < LineCount; i++)
        {
            rows.Add(i);

            if (Collapsed![i])
            {
                i = FoldEnd![i] - 1;
            }
        }

        Rows = [.. rows];
    }

    private int LineCount => Lines.LineCount;

    private ReadOnlySpan<char> Line(int index) => Lines.GetLine(index, Scratch);

    public void Build(Ui ui)
    {
        var lineHeight = Font.LineHeight / ui.Scale;
        FoldColumnPixels = FoldEnd == null ? 0 : ui.Px(FoldColumn);
        GutterWidth = (Font.Measure("0") * Digits) + ui.Px(GutterPadding * 2) + FoldColumnPixels;
        PaddingPixels = ui.Px(TextPadding);
        GutterPaddingPixels = ui.Px(GutterPadding);

        using var column = ui.Node().Expand().FlowDir(Axis.Y).Enter();

        if (FindOpen)
        {
            BuildFindBar(ui);
        }

        var scroll = ui.Node().Expand().ScrollY().Clip().Background(Theme.AppMiddle);
        ViewRect = scroll.Rect;
        HandleInput(ui, scroll);

        if (RevealMatch && CurrentMatch >= 0)
        {
            RevealMatch = false;
            Unfold(Matches[CurrentMatch].Line);
            scroll.ScrollIntoView((RowOf(Matches[CurrentMatch].Line) * Font.LineHeight) + PaddingPixels - (ViewRect.Height / 3), Font.LineHeight + (ViewRect.Height * 2 / 3));
            ScrollToColumn(Matches[CurrentMatch].Column);
        }

        using var scope = scroll.Enter();
        ui.Node(Size.Expand(), RowCount * lineHeight + (TextPadding * 2)).OnDraw(DrawLines);
    }

    private void BuildFindBar(Ui ui)
    {
        using var bar = ui.Node().ExpandWidth().Height(FindBarHeight).PaddingX(8).Gap(6).AlignContentY(0.5f).Background(Theme.AppSoft).Enter();
        ui.SetFont(Sidebar.BodyFont);

        var field = ui.Node().Width(280).Height(Sidebar.ControlHeight).PaddingX(8).AlignContentY(0.5f).Clip()
            .Background(Theme.AppMiddle, 4).Border(Theme.Border, 1, 4);

        if (FocusFind)
        {
            FocusFind = false;
            ui.Focus(field);
        }

        // Escape leaves the field as it is read, so check for it while the field still has the focus
        var escaped = field.Focusable(FocusKind.Text) && ui.Input.Keys.Contains(UiKey.Escape);
        ui.TextField(field, ref FindText, "Find\u2026", Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out var submitted);

        if (!string.Equals(FindText, MatchedText, StringComparison.Ordinal))
        {
            FindMatches();
        }

        if (submitted)
        {
            StepMatch(ui.Input.Shift ? -1 : 1);
        }

        ui.Text(MatchCountText).TextColor(Theme.ContrastSoft).Width(90);

        if (BarButton(ui, "Previous"))
        {
            StepMatch(-1);
        }

        if (BarButton(ui, "Next"))
        {
            StepMatch(1);
        }

        ui.Node().ExpandWidth();

        if (BarButton(ui, "Close") || escaped)
        {
            FindOpen = false;
        }
    }

    private static bool BarButton(Ui ui, string text)
    {
        using var slot = ui.Node().Width(80).Enter();
        return Sidebar.Button(ui, text);
    }

    /// <summary>Finds every case-insensitive occurrence of the find text.</summary>
    private void FindMatches()
    {
        MatchedText = FindText;
        Matches.Clear();
        CurrentMatch = -1;

        if (FindText.Length > 0)
        {
            for (var i = 0; i < LineCount; i++)
            {
                var line = Line(i);
                var start = 0;

                while (start <= line.Length - FindText.Length)
                {
                    var found = line[start..].IndexOf(FindText, StringComparison.OrdinalIgnoreCase);

                    if (found < 0)
                    {
                        break;
                    }

                    Matches.Add((i, start + found));
                    start += found + FindText.Length;
                }
            }
        }

        if (Matches.Count > 0)
        {
            CurrentMatch = 0;
            RevealMatch = true;
        }

        UpdateMatchCount();
    }

    private void StepMatch(int direction)
    {
        if (Matches.Count == 0)
        {
            return;
        }

        CurrentMatch = (CurrentMatch + direction + Matches.Count) % Matches.Count;
        RevealMatch = true;
        UpdateMatchCount();
    }

    private void UpdateMatchCount()
    {
        if (FindText.Length == 0)
        {
            MatchCountText = string.Empty;
            return;
        }

        MatchCountText = Matches.Count == 0 ? "No results" : string.Create(CultureInfo.InvariantCulture, $"{CurrentMatch + 1} of {Matches.Count}");
    }

    /// <summary>Scrolls sideways so the column is in view.</summary>
    private void ScrollToColumn(int column)
    {
        var charWidth = Font.Measure("0");
        var x = column * charWidth;
        var visible = ViewRect.Width - GutterWidth - (PaddingPixels * 2) - (FindText.Length * charWidth);

        if (x < ScrollX || x > ScrollX + visible)
        {
            ScrollX = Math.Max(0, x - (visible / 2));
        }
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

        var inGutter = scroll.OnHover() && input.MouseX < ViewRect.X + GutterWidth;
        var inFoldColumn = FoldEnd != null && inGutter && input.MouseX >= ViewRect.X + GutterWidth - FoldColumnPixels - GutterPaddingPixels;
        var hoveredFold = inFoldColumn ? PositionAt(input.MouseX, input.MouseY, scroll.ScrollOffset).Line : -1;
        var onFoldMarker = hoveredFold >= 0 && FoldEnd![hoveredFold] >= 0;

        // A press on a fold marker toggles the block and does not start a selection
        if (inFoldColumn && scroll.OnPress())
        {
            PressedFold = true;

            if (onFoldMarker)
            {
                ToggleFold(hoveredFold);
            }
        }

        if (!input.MouseDown)
        {
            PressedFold = false;
        }

        if (!PressedFold && scroll.OnDrag(out _))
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

        if (onFoldMarker)
        {
            scroll.Cursor(UiCursor.Hand);
        }
        else if (inGutter)
        {
            scroll.Cursor(UiCursor.Default);
        }
        else
        {
            scroll.Cursor(UiCursor.Text);
        }

        // The app's Ctrl+F finds in packages, so the key is taken here while the text is hovered
        if (input.CtrlPressed(UiKey.F) && (scroll.OnHover() || FindOpen))
        {
            input.Keys.Remove(UiKey.F);
            FindOpen = true;
            FocusFind = true;
        }

        if (ui.KeysTaken)
        {
            return;
        }

        if (FindOpen && input.Keys.Contains(UiKey.F3))
        {
            StepMatch(input.Shift ? -1 : 1);
        }

        if (input.CtrlPressed(UiKey.A))
        {
            Anchor = (0, 0);
            Head = (LineCount - 1, Line(LineCount - 1).Length);
        }

        if (input.CtrlPressed(UiKey.C) && Anchor != Head)
        {
            Clipboard.SetText(SelectedText());
        }
    }

    private (int Line, int Column) PositionAt(float x, float y, float scrollY)
    {
        var row = (int)((y - ViewRect.Y + scrollY - PaddingPixels) / Font.LineHeight);
        var line = LineAt(Math.Clamp(row, 0, RowCount - 1));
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
        var last = Math.Min(RowCount, first + (int)(ViewRect.Height / lineHeight) + 2);
        var textWidth = ViewRect.Right - (rect.X + GutterWidth);
        var (start, end) = Selection();
        Span<char> number = stackalloc char[12];

        list.Rect(rect.X, ViewRect.Y, GutterWidth, ViewRect.Height, Theme.AppSoft);

        for (var row = first; row < last; row++)
        {
            var i = LineAt(row);
            var y = rect.Y + padding + (row * lineHeight);
            var line = Line(i);

            if (i >= start.Line && i <= end.Line && Anchor != Head)
            {
                var from = i == start.Line ? start.Column : 0;
                var to = i == end.Line ? end.Column : line.Length + 1;
                var x = Math.Max(textLeft + (from * charWidth), rect.X + GutterWidth);
                list.Rect(x, y, textLeft + (to * charWidth) - x, lineHeight, Rgba.WithAlpha(Theme.Accent, 0.4f));
            }

            DrawMatches(list, i, y, textLeft, charWidth);

            (i + 1).TryFormat(number, out var written, default, CultureInfo.InvariantCulture);
            var numberWidth = Font.Measure(number[..written]);
            list.Text(Font, number[..written], rect.X + GutterWidth - FoldColumnPixels - GutterPaddingPixels - numberWidth, y, Theme.ContrastSoft);

            if (FoldEnd != null && FoldEnd[i] >= 0)
            {
                DrawFoldMarker(list, rect.X + GutterWidth - FoldColumnPixels - (GutterPaddingPixels / 2), y, Collapsed![i]);
            }

            // Skip whole characters left of the view so the clip only trims the last one
            var skipped = Math.Min(line.Length, (int)(ScrollX / charWidth));
            var x0 = textLeft + (skipped * charWidth);
            var maxWidth = textWidth - (x0 - (rect.X + GutterWidth));

            if (Highlight)
            {
                DrawHighlighted(list, line, skipped, x0, y, charWidth, maxWidth);
            }
            else
            {
                list.Text(Font, line[skipped..], x0, y, Theme.Contrast, maxWidth);
            }
        }
    }

    /// <summary>A boxed minus for an open block or plus for a collapsed one, centred in the fold column.</summary>
    private void DrawFoldMarker(DrawList list, float left, float y, bool collapsed)
    {
        var size = MathF.Round(FoldColumnPixels * 0.65f);
        var x = MathF.Round(left + ((FoldColumnPixels - size) / 2));
        var top = MathF.Round(y + ((Font.LineHeight - size) / 2));
        var stroke = MathF.Max(1, MathF.Round(size / 9));
        var mid = MathF.Round(size / 2) - MathF.Floor(stroke / 2);
        var inset = MathF.Round(size / 4);

        list.Rect(x, top, size, size, Theme.Border);
        list.Rect(x + stroke, top + stroke, size - (2 * stroke), size - (2 * stroke), Theme.AppSoft);
        list.Rect(x + inset, top + mid, size - (2 * inset), stroke, Theme.ContrastSoft);

        if (collapsed)
        {
            list.Rect(x + mid, top + inset, stroke, size - (2 * inset), Theme.ContrastSoft);
        }
    }

    private void DrawMatches(DrawList list, int line, float y, float textLeft, float charWidth)
    {
        if (Matches.Count == 0)
        {
            return;
        }

        var width = FindText.Length * charWidth;
        var first = Matches.BinarySearch((line, -1));

        for (var m = ~first; m < Matches.Count && Matches[m].Line == line; m++)
        {
            var color = m == CurrentMatch ? Rgba.WithAlpha(Theme.Accent, 0.7f) : Rgba.WithAlpha(Theme.Accent, 0.3f);
            list.Rect(textLeft + (Matches[m].Column * charWidth), y, width, Font.LineHeight, color);
        }
    }

    /// <summary>Draws a line in runs of one colour: quoted strings, numbers, comments and the true, false and null keywords.</summary>
    private static void DrawHighlighted(DrawList list, ReadOnlySpan<char> line, int skipped, float x0, float y, float charWidth, float maxWidth)
    {
        var start = 0;

        while (start < line.Length)
        {
            var (length, color) = NextToken(line, start);
            var end = start + length;

            if (end > skipped)
            {
                var from = Math.Max(start, skipped);
                var x = x0 + ((from - skipped) * charWidth);
                var available = maxWidth - (x - x0);

                if (available <= 0)
                {
                    return;
                }

                list.Text(Font, line[from..end], x, y, color, available);
            }

            start = end;
        }
    }

    private static (int Length, uint Color) NextToken(ReadOnlySpan<char> line, int start)
    {
        var rest = line[start..];
        var c = rest[0];

        if (rest.StartsWith("//") || rest.StartsWith("<!--"))
        {
            return (rest.Length, CommentColor);
        }

        if (c == '"')
        {
            var end = 1;

            while (end < rest.Length && rest[end] != '"')
            {
                end += rest[end] == '\\' ? 2 : 1;
            }

            return (Math.Min(end + 1, rest.Length), StringColor);
        }

        var wordStart = start == 0 || !IsWordChar(line[start - 1]);

        if (wordStart && (char.IsAsciiDigit(c) || (c == '-' && rest.Length > 1 && char.IsAsciiDigit(rest[1]))))
        {
            var end = 1;

            while (end < rest.Length && (char.IsAsciiLetterOrDigit(rest[end]) || rest[end] is '.' or '-' or '+'))
            {
                end++;
            }

            return (end, NumberColor);
        }

        if (IsWordChar(c))
        {
            var end = 1;

            while (end < rest.Length && IsWordChar(rest[end]))
            {
                end++;
            }

            var word = rest[..end];
            var keyword = word is "true" or "false" or "null";
            return (end, keyword ? KeywordColor : Theme.Contrast);
        }

        var run = 1;

        while (run < rest.Length && !IsWordChar(rest[run]) && rest[run] is not ('"' or '/' or '<' or '-'))
        {
            run++;
        }

        return (run, Theme.Contrast);
    }

    private static bool IsWordChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '_' or '.';
}
