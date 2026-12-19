using System.Globalization;

namespace FastUi;

/// <summary>
/// Read-only table of text cells with virtualized rows, like a WinForms data grid. Click or the arrow keys select a
/// row and Ctrl+C copies it as tab separated cells.
/// </summary>
internal sealed class GridView : IResourceViewer
{
    private const float RowHeight = 24;
    private const float HeaderHeight = 26;

    /// <summary>Width of the row count at the end of the header, kept empty on rows so columns line up.</summary>
    private const float CountWidth = 48;

    private readonly string[] Headers;
    private readonly float[] Weights;
    private readonly string[][] Rows;
    private readonly string CountText;
    private bool RevealSelection;

    public GridView(string tabName, string[] headers, float[] weights, string[][] rows)
    {
        TabName = tabName;
        Headers = headers;
        Weights = weights;
        Rows = rows;
        CountText = rows.Length.ToString(CultureInfo.InvariantCulture);
    }

    public string TabName { get; }

    /// <summary>Selected row, or -1.</summary>
    public int SelectedRow { get; private set; } = -1;

    /// <summary>Called on the UI thread when the selected row changes.</summary>
    public Action<int>? SelectionChanged { get; init; }

    public void Select(int index)
    {
        if (index == SelectedRow)
        {
            return;
        }

        SelectedRow = index;
        SelectionChanged?.Invoke(index);
    }

    public void Build(Ui ui)
    {
        using var pane = ui.Node().Expand().FlowDir(Axis.Y).Background(Theme.AppMiddle).Enter();
        ui.SetFont(Sidebar.BodyFont);

        using (ui.Node().ExpandWidth().Height(HeaderHeight).PaddingX(10).Gap(12).AlignContentY(0.5f).Enter())
        {
            ui.SetTextColor(Theme.ContrastSoft);

            for (var i = 0; i < Headers.Length; i++)
            {
                using var id = ui.PushId(i);
                ui.Text(Headers[i]).ExpandWidth(Weights[i]);
            }

            using (ui.Node().Width(CountWidth).AlignContentX(1).Enter())
            {
                ui.SetFont(Sidebar.SmallFont);
                ui.Text(CountText);
            }
        }

        ui.Node(Size.Expand(), 1).Background(Theme.Border);
        HandleKeys(ui);

        var list = ui.Node().Expand().FlowDir(Axis.Y).ScrollY();

        if (RevealSelection && list.Rect.Height > 0)
        {
            RevealSelection = false;
            list.ScrollIntoView(ui.Px(SelectedRow * RowHeight), ui.Px(RowHeight));
        }

        var (first, last) = ui.VisibleRows(list, Rows.Length, RowHeight);

        using var scope = list.Enter();
        ui.Node(1, first * RowHeight);

        for (var i = first; i < last; i++)
        {
            using var id = ui.PushId(i);
            BuildRow(ui, i);
        }

        ui.Node(1, (Rows.Length - last) * RowHeight);
    }

    private void BuildRow(Ui ui, int index)
    {
        var row = ui.Node().ExpandWidth().Height(RowHeight).PaddingX(10).Gap(12).AlignContentY(0.5f).Clip();

        if (index == SelectedRow)
        {
            row.Background(Theme.HoverAccent);
        }
        else if (row.OnHover())
        {
            row.Background(Theme.Border);
        }
        else if (index % 2 == 0)
        {
            row.Background(Theme.AppSoft);
        }

        if (row.OnPress())
        {
            Select(index);
        }

        using var scope = row.Enter();
        var cells = Rows[index];

        for (var i = 0; i < cells.Length; i++)
        {
            using var id = ui.PushId(i);
            ui.Text(cells[i]).ExpandWidth(Weights[i]);
        }

        ui.Node(CountWidth, 1);
    }

    private void HandleKeys(Ui ui)
    {
        if (ui.TextFocused || Rows.Length == 0)
        {
            return;
        }

        var index = SelectedRow;
        var moved = false;

        foreach (var key in ui.Input.Keys)
        {
            if (key is UiKey.Up or UiKey.Down or UiKey.Home or UiKey.End)
            {
                moved = true;
            }

            index = key switch
            {
                UiKey.Up => index - 1,
                UiKey.Down => index + 1,
                UiKey.Home => 0,
                UiKey.End => Rows.Length - 1,
                _ => index,
            };
        }

        index = Math.Clamp(index, 0, Rows.Length - 1);

        if (moved && index != SelectedRow)
        {
            Select(index);
            RevealSelection = true;
        }

        if (SelectedRow >= 0 && ui.Input.CtrlPressed(UiKey.C))
        {
            ui.Window.SetClipboard(string.Join('\t', Rows[SelectedRow]));
        }
    }

    public void Dispose()
    {
    }
}
