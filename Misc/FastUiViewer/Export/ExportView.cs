using System.Diagnostics;
using System.Globalization;

namespace FastUi;

/// <summary>
/// A folder export in Source 2 Viewer's windows: the output type of each file type when decompiling, the folder
/// picker, then the progress of the export.
/// </summary>
internal sealed class ExportView(FolderExport export) : IDisposable
{
    // Client sizes of Source 2 Viewer's output types and progress forms
    private const float TypesWidth = 493;
    private const float TypesHeight = 563;
    private const float ProgressWidth = 704;
    private const float ProgressHeight = 162;

    private readonly Dialog TypesDialog = new();
    private readonly Dialog ProgressDialog = new();
    private string? OutputPath;
    private int ShownProcessed = -1;
    private string ProgressText = string.Empty;
    private string? DoneText;
    private bool AskingForFolder;

    /// <summary>Window the folder picker is owned by.</summary>
    public required nint Owner { get; init; }

    /// <summary>Whether a window of the export is still open; once none is, the export can be disposed.</summary>
    public bool IsOpen => AskingForFolder || TypesDialog.IsOpen || ProgressDialog.IsOpen;

    /// <summary>Not exporting right now, for screenshots to wait on.</summary>
    public bool IsReady => !export.Started || export.Finished;

    /// <summary>Asks for the output types when decompiling, or goes straight to the folder.</summary>
    public void Start()
    {
        if (export.Decompile)
        {
            TypesDialog.Open("Select output file types\u2026", TypesWidth, TypesHeight, BuildTypes);
            return;
        }

        ChooseFolderAndStart();
    }

    private void ChooseFolderAndStart()
    {
        AskingForFolder = true;
        FileDialog.PickFolders(Owner, "Choose which folder to extract files to", multiple: false, StartInFolder, () => AskingForFolder = false);
    }

    private void StartInFolder(string[] folders)
    {
        var path = folders[0];
        AskingForFolder = false;
        OutputPath = path;
        export.Start(path);
        ProgressDialog.Open("Extracting files\u2026", ProgressWidth, ProgressHeight, BuildProgress);
    }

    private void BuildTypes(Ui ui)
    {
        ui.Text("Select which output types you would like each compiled file to export as.");

        using (ui.Node().ExpandWidth().ExpandHeight().FlowDir(Axis.Y).Gap(4).ScrollY().Enter())
        {
            using (ui.Node().ExpandWidth().Height(24).Gap(8).AlignContentY(0.5f).Enter())
            {
                ui.Text("Input").Width(Size.Expand());
                ui.Text("Output").Width(Size.Expand(2));
                ui.Text("Count").Width(60);
            }

            for (var i = 0; i < export.Types.Length; i++)
            {
                using var id = ui.PushId(i);
                var type = export.Types[i];

                using var row = ui.Node().ExpandWidth().Height(Sidebar.ControlHeight).Gap(8).AlignContentY(0.5f).Enter();
                ui.Text(type.TypeName).Width(Size.Expand());
                Sidebar.DropdownField(ui, type.Options, default, ref type.Selected, ref type.Open, Size.Expand(2));
                ui.Text(type.CountText).Width(60).TextColor(Theme.ContrastSoft);
            }
        }

        using var buttons = ui.Node().ExpandWidth().Height(26).Enter();
        ui.Node().ExpandWidth();

        using var button = ui.Node().Width(88).Enter();

        if (Sidebar.Button(ui, "Continue"))
        {
            TypesDialog.Close();
            ChooseFolderAndStart();
        }
    }

    private void BuildProgress(Ui ui)
    {
        while (export.Failures.TryDequeue(out var failure))
        {
            Log.Error(nameof(ExportView), failure);
        }

        var processed = export.Processed;

        if (processed != ShownProcessed)
        {
            ShownProcessed = processed;
            ProgressText = string.Create(CultureInfo.InvariantCulture, $"{processed} / {export.Total}: {export.Current}");
        }

        var fraction = export.Total == 0 ? 1f : (float)processed / export.Total;

        using (ui.Node().ExpandWidth().Height(30).MarginTop(4).Background(Theme.AppSoft, 3).Border(Theme.Border, 1, 3).Enter())
        {
            ui.Node(Size.Percent(fraction * 100), Size.Expand()).Background(Theme.Accent, 3);
        }

        using (ui.Node().ExpandWidth().Height(24).AlignContentY(0.5f).Clip().Enter())
        {
            if (export.Finished)
            {
                DoneText ??= DescribeDone();
                ui.Text(DoneText);
            }
            else
            {
                ui.Text(ProgressText).TextColor(Theme.ContrastSoft);
            }
        }

        using var buttons = ui.Node().ExpandWidth().Height(26).Gap(8).Enter();
        ui.Node().ExpandWidth();

        if (export.Finished)
        {
            using (ui.Node().Width(110).Enter())
            {
                if (Sidebar.Button(ui, "Open folder"))
                {
                    Process.Start(new ProcessStartInfo(OutputPath!) { UseShellExecute = true })?.Dispose();
                }
            }

            using var close = ui.Node().Width(88).Enter();

            if (Sidebar.Button(ui, "Close"))
            {
                ProgressDialog.Close();
            }

            return;
        }

        using var cancel = ui.Node().Width(88).Enter();

        if (Sidebar.Button(ui, "Cancel"))
        {
            export.RequestCancel();
            ProgressDialog.Close();
        }
    }

    private string DescribeDone()
    {
        var seconds = export.Elapsed.TotalSeconds;

        if (export.Failed == 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"Export completed in {seconds:0.0} s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"Export completed in {seconds:0.0} s, {Plural.Count(export.Failed, "file", "files")} failed, see the console");
    }

    /// <summary>Cancels the export if it still runs and closes its windows.</summary>
    public void Dispose()
    {
        TypesDialog.Close();
        ProgressDialog.Close();
        export.Dispose();
    }
}
