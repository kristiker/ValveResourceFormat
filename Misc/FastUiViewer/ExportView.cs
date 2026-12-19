using System.Diagnostics;
using System.Globalization;

namespace FastUi;

/// <summary>
/// Tab of a folder export: the output type of each file type when decompiling, then progress and failures, like
/// Source 2 Viewer's output types and progress dialogs.
/// </summary>
internal sealed class ExportView(FolderExport export, string title) : IDisposable
{
    private readonly List<string> Failures = [];
    private string? OutputPath;
    private int ShownProcessed = -1;
    private string ProgressText = string.Empty;
    private string? DoneText;

    /// <summary>Asks for the folder to export to; returns null when cancelled.</summary>
    public required Func<string?> PickFolder { get; init; }

    /// <summary>Not exporting right now, for screenshots to wait on.</summary>
    public bool IsReady => !export.Started || export.Finished;

    public void Build(Ui ui)
    {
        using var pane = ui.Node().Expand().AlignContentX(0.5f).Enter();
        ui.DrawBackground(Theme.AppSoft);

        using var column = ui.Node().Width(520).ExpandHeight().FlowDir(Axis.Y).PaddingY(12).PaddingLeft(2).PaddingRight(20).Gap(18).ScrollY().Enter();

        ui.SetFont(Sidebar.BodyFont);
        ui.Text(title).TextColor(Theme.Contrast);

        if (!export.Started)
        {
            BuildChoices(ui);
            return;
        }

        BuildProgress(ui);
    }

    private void BuildChoices(Ui ui)
    {
        if (export.Decompile)
        {
            using var section = Sidebar.Section(ui, "Output Types", Theme.AppSoft);

            for (var i = 0; i < export.Types.Length; i++)
            {
                using var id = ui.PushId(i);
                var type = export.Types[i];
                Sidebar.Dropdown(ui, string.Create(CultureInfo.InvariantCulture, $"{type.TypeName} ({type.Count})"), type.Options, ref type.Selected, ref type.Open);
            }
        }

        if (Sidebar.Button(ui, "Choose folder and export") && PickFolder() is { } path)
        {
            OutputPath = path;
            export.Start(path);
        }
    }

    private void BuildProgress(Ui ui)
    {
        while (export.Failures.TryDequeue(out var failure))
        {
            Failures.Add(failure);
        }

        var processed = export.Processed;

        if (processed != ShownProcessed)
        {
            ShownProcessed = processed;
            ProgressText = string.Create(CultureInfo.InvariantCulture, $"{processed} / {export.Total}");
        }

        using (Sidebar.Section(ui, "Progress", Theme.AppSoft))
        {
            var fraction = export.Total == 0 ? 1f : (float)processed / export.Total;

            using (ui.Node().ExpandWidth().Height(6).Background(Theme.AppMiddle, 3).Enter())
            {
                ui.Node(Size.Percent(fraction * 100), Size.Expand()).Background(Theme.Accent, 3);
            }

            Sidebar.Info(ui, "Files", ProgressText);

            if (!export.Finished)
            {
                ui.Text(export.Current).TextColor(Theme.ContrastSoft);

                if (Sidebar.Button(ui, "Cancel"))
                {
                    export.RequestCancel();
                }
            }
            else
            {
                DoneText ??= DescribeDone();
                ui.Text(DoneText).TextColor(Theme.Contrast);

                if (Sidebar.Button(ui, "Open folder"))
                {
                    Process.Start(new ProcessStartInfo(OutputPath!) { UseShellExecute = true })?.Dispose();
                }
            }
        }

        if (Failures.Count == 0)
        {
            return;
        }

        using (Sidebar.Section(ui, "Failures", Theme.AppSoft))
        {
            for (var i = 0; i < Failures.Count; i++)
            {
                using var id = ui.PushId(i);
                ui.Text(Failures[i]).TextColor(Theme.ContrastSoft);
            }
        }
    }

    private string DescribeDone()
    {
        var seconds = export.Elapsed.TotalSeconds;

        if (export.Failed == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"Export completed in {seconds:0.0} s");
        }

        var noun = export.Failed == 1 ? "file" : "files";
        return string.Create(CultureInfo.InvariantCulture, $"Export completed in {seconds:0.0} s, {export.Failed} {noun} failed");
    }

    public void Dispose() => export.Dispose();
}
