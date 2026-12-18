using System.Globalization;

namespace FastUi;

/// <summary>
/// Source 2 Viewer on FastUi: opens a package and browses it.
/// </summary>
internal sealed class ViewerApp : UiApp
{
    private const string DefaultPackage = @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo\pak01_dir.vpk";

    private Font Font = null!;
    private IconSet Icons = null!;
    private PackageTree Tree = null!;
    private PackageView? View;
    private string StatusText = string.Empty;
    private bool StartInGrid;

    public override string Title => "Source 2 Viewer (FastUi)";
    public override uint ClearColor => Theme.App;
    public override bool IsReady => Tree.Done;

    public override void Prepare(IReadOnlyList<string> args, Action wake)
    {
        StartInGrid = args.Contains("--grid");
        var path = args.FirstOrDefault(arg => !arg.StartsWith("--", StringComparison.Ordinal)) ?? DefaultPackage;
        path = Path.GetFullPath(path);
        Tree = PackageTree.Load(path, wake);
    }

    public override void Initialize(Ui ui, Font font)
    {
        Font = font;
        Icons = new IconSet(font.Atlas);
    }

    public override void Build(Ui ui)
    {
        ui.SetFont(Font);
        ui.SetTextColor(Theme.Contrast);
        ui.CurrentNode.FlowDir(Axis.Y);

        using (ui.Node().Expand().Enter())
        {
            BuildBody(ui);
        }

        using (ui.Node().ExpandWidth().Height(30).PaddingX(12).Gap(24).AlignContentY(0.5f).Enter())
        {
            ui.DrawBackground(Theme.AppMiddle);
            ui.SetTextColor(Theme.ContrastSoft);
            ui.Text(StatusText).ExpandWidth();
            ui.Text(HostStatus);
        }
    }

    private void BuildBody(Ui ui)
    {
        if (!Tree.Done)
        {
            ui.CurrentNode.AlignContent(0.5f);
            ui.Text("Loading " + Path.GetFileName(Tree.Path)).TextColor(Theme.ContrastSoft);
            return;
        }

        if (Tree.Error != null)
        {
            ui.CurrentNode.AlignContent(0.5f);
            ui.Text(Tree.Error).TextColor(Theme.ContrastSoft);
            return;
        }

        if (View == null)
        {
            View = new PackageView(Tree, Icons) { GridMode = StartInGrid };
            StatusText = string.Create(CultureInfo.InvariantCulture, $"{Tree.EntryCount} entries, loaded in {Tree.LoadMilliseconds:0} ms");
        }

        View.Build(ui);
    }
}
