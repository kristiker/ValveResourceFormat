using System.Globalization;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>Source 2 Viewer's settings, saved on every change. Renderer settings apply to views opened afterwards.</summary>
internal sealed class SettingsView
{
    private static readonly int[] TextureSizes = [256, 512, 1024, 2048, 4096, 10240];
    private static readonly string[] TextureSizeNames = ["256", "512", "1024", "2048", "4096", "Unlimited"];
    private static readonly int[] ShadowResolutions = [512, 1024, 2048, 4096];
    private static readonly string[] ShadowQualityNames = ["Low", "Medium", "High", "Very High"];
    private static readonly int[] SampleOptions = [0, 2, 4, 8, 16];
    private static readonly string[] SampleNames = ["None", "2x MSAA", "4x MSAA", "8x MSAA", "16x MSAA"];

    /// <summary>A slider over a range, with the shown text rebuilt only when the value changes.</summary>
    private sealed class RangeSlider(string label, float min, float max, string format, Func<float> get, Action<float> set)
    {
        private float Shown = float.NaN;
        private string Text = string.Empty;

        public void Build(Ui ui)
        {
            var value = get();

            if (value != Shown)
            {
                Shown = value;
                Text = value.ToString(format, CultureInfo.InvariantCulture);
            }

            var t = (value - min) / (max - min);

            if (Sidebar.SliderContinuous(ui, label, Text, ref t))
            {
                set(MathF.Round(min + (t * (max - min)), 1));
                AppSettings.Save();
            }
        }
    }

    private readonly RangeSlider[] CameraSliders =
    [
        new("Camera FOV", 1, 170, "0", static () => AppSettings.FieldOfView, static v => AppSettings.FieldOfView = v),
        new("Viewmodel FOV", 40, 80, "0", static () => AppSettings.ViewmodelFieldOfView, static v => AppSettings.ViewmodelFieldOfView = v),
        new("Mouse sensitivity", 0, 8, "0.0", static () => AppSettings.MouseSensitivity, static v => AppSettings.MouseSensitivity = v),
    ];

    private readonly RangeSlider FontSizeSlider = new("Text viewer font size", 8, 24, "0", static () => AppSettings.TextViewerFontSize, static v => AppSettings.TextViewerFontSize = (int)MathF.Round(v));
    private readonly RangeSlider VolumeSlider = new("Volume", 0, 1, "0%", static () => AppSettings.Volume, static v => AppSettings.Volume = v);

    private int TextureSize = Math.Max(0, Array.IndexOf(TextureSizes, AppSettings.MaxTextureSize));
    private int ShadowQuality = Math.Max(0, Array.IndexOf(ShadowResolutions, AppSettings.ShadowResolution));
    private int Samples = Math.Max(0, Array.IndexOf(SampleOptions, AppSettings.AntiAliasingSamples));
    private static readonly string[] ThemeNames = ["System", "Light", "Dark"];
    internal static readonly string[] UpdateChannelNames = ["Stable releases", "Dev builds"];
    private bool UpdateChannelOpen;
    private bool ThemeOpen;
    private bool TextureSizeOpen;
    private bool ShadowQualityOpen;
    private bool SamplesOpen;

    public void Build(Ui ui)
    {
        using var pane = ui.Node().Expand().AlignContentX(0.5f).Enter();
        ui.DrawBackground(Theme.AppSoft);

        using var column = ui.Node().Width(440).ExpandHeight().FlowDir(Axis.Y).PaddingY(12).PaddingLeft(2).PaddingRight(20).Gap(18).ScrollY().Enter();

        using (Sidebar.Section(ui, "Appearance", Theme.AppSoft))
        {
            var theme = AppSettings.Theme;

            if (Sidebar.Dropdown(ui, "Theme", ThemeNames, ref theme, ref ThemeOpen))
            {
                AppSettings.Theme = theme;
                AppSettings.Save();
                Theme.Apply(Theme.WantsLight(theme));
                Sidebar.Icons.SetLight(Theme.IsLight);
            }
        }

        using (Sidebar.Section(ui, "Explorer", Theme.AppSoft))
        {
            Toggle(ui, "Open explorer on start", AppSettings.OpenExplorerOnStart, static v => AppSettings.OpenExplorerOnStart = v);
        }

        using (Sidebar.Section(ui, "Quick File Preview", Theme.AppSoft))
        {
            Toggle(ui, "Preview files after selecting", AppSettings.QuickFilePreview, static v => AppSettings.QuickFilePreview = v);
            Toggle(ui, "Auto play sounds", AppSettings.AutoPlaySounds, static v => AppSettings.AutoPlaySounds = v);
        }

        using (Sidebar.Section(ui, "Video", Theme.AppSoft))
        {
            if (Sidebar.Dropdown(ui, "Max texture size", TextureSizeNames, ref TextureSize, ref TextureSizeOpen))
            {
                AppSettings.MaxTextureSize = TextureSizes[TextureSize];
                AppSettings.Save();
            }

            if (Sidebar.Dropdown(ui, "Shadow quality", ShadowQualityNames, ref ShadowQuality, ref ShadowQualityOpen))
            {
                AppSettings.ShadowResolution = ShadowResolutions[ShadowQuality];
                AppSettings.Save();
            }

            if (Sidebar.Dropdown(ui, "Anti-aliasing", SampleNames, ref Samples, ref SamplesOpen))
            {
                AppSettings.AntiAliasingSamples = SampleOptions[Samples];
                AppSettings.Save();
            }

            var vsync = AppSettings.VerticalSync;

            if (Sidebar.Checkbox(ui, "Vertical Sync", ref vsync))
            {
                AppSettings.VerticalSync = vsync;
                AppSettings.Save();
                ui.Window.SetVerticalSync(vsync);
            }

            Toggle(ui, "Display FPS", AppSettings.DisplayFps, static v => AppSettings.DisplayFps = v);
        }

        using (Sidebar.Section(ui, "Text Viewer", Theme.AppSoft))
        {
            var fontSize = AppSettings.TextViewerFontSize;
            FontSizeSlider.Build(ui);

            if (AppSettings.TextViewerFontSize != fontSize)
            {
                CodeView.SetFontSize(AppSettings.TextViewerFontSize, ui.Scale, CodeView.Font.Atlas);
            }
        }

        using (Sidebar.Section(ui, "Camera", Theme.AppSoft))
        {
            for (var i = 0; i < CameraSliders.Length; i++)
            {
                using var id = ui.PushId(i);
                CameraSliders[i].Build(ui);
            }

            Toggle(ui, "Smooth camera", AppSettings.SmoothCamera, static v => AppSettings.SmoothCamera = v);
        }

        using (Sidebar.Section(ui, "Audio", Theme.AppSoft))
        {
            VolumeSlider.Build(ui);
        }

        using (Sidebar.Section(ui, "Updates", Theme.AppSoft))
        {
            var check = AppSettings.CheckForUpdates;

            if (Sidebar.Checkbox(ui, "Check for updates automatically", ref check))
            {
                AppSettings.CheckForUpdates = check;
                UpdateCheck.Refresh();
            }

            var channel = AppSettings.UpdateChannel;

            if (Sidebar.Dropdown(ui, "Update channel", UpdateChannelNames, ref channel, ref UpdateChannelOpen))
            {
                AppSettings.UpdateChannel = channel;
                UpdateCheck.Refresh();
            }
        }

        BuildGameSearchPaths(ui);

        using (Sidebar.Section(ui, "Recent Files", Theme.AppSoft))
        {
            if (Sidebar.Button(ui, "Clear recent files"))
            {
                AppSettings.ClearRecentFiles();
            }
        }
    }

    /// <summary>Folders, packages and gameinfo.gi files searched for referenced files, as in Source 2 Viewer's settings.</summary>
    private void BuildGameSearchPaths(Ui ui)
    {
        using var section = Sidebar.Section(ui, "Game Content Search Paths", Theme.AppSoft);
        var paths = AppSettings.GameSearchPaths;

        for (var i = 0; i < paths.Count; i++)
        {
            using var id = ui.PushId(i);
            var selected = i == SelectedSearchPath;
            var row = ui.Node().ExpandWidth().Height(Sidebar.ControlHeight).PaddingX(6).AlignContentY(0.5f).Clip();

            if (selected)
            {
                row.Background(Theme.HoverAccent, 4);
            }
            else if (row.OnHover())
            {
                row.Background(Theme.Border, 4);
            }

            if (row.OnClick())
            {
                SelectedSearchPath = i;
            }

            using var scope = row.Enter();
            ui.Text(paths[i]).TextColor(selected ? Theme.Contrast : Theme.ContrastSoft);
        }

        using (Sidebar.ButtonRow(ui))
        {
            if (Sidebar.Button(ui, "Add .vpk or gameinfo.gi"))
            {
                FileDialog.OpenSearchPath(ui.Window.NativeHandle, AddSearchPathFile);
            }

            if (Sidebar.Button(ui, "Add folder"))
            {
                FileDialog.PickFolders(ui.Window.NativeHandle, "Choose a folder to search", multiple: false, static folders => AppSettings.AddGameSearchPath(folders[0]));
            }

            if (SelectedSearchPath < paths.Count && Sidebar.Button(ui, "Remove"))
            {
                AppSettings.RemoveGameSearchPath(paths[SelectedSearchPath]);
                SelectedSearchPath = int.MaxValue;
            }
        }
    }

    private int SelectedSearchPath = int.MaxValue;

    private static void AddSearchPathFile(string file)
    {
        // A chunk of a split package stands for its directory file
        if (PackageFileNames.TryGetArchiveChunkDirectoryFile(file, out var directoryFile))
        {
            file = directoryFile;
        }

        AppSettings.AddGameSearchPath(file);
    }

    private static void Toggle(Ui ui, string label, bool value, Action<bool> set)
    {
        using var id = ui.PushId(label.GetHashCode(StringComparison.Ordinal));

        if (Sidebar.Checkbox(ui, label, ref value))
        {
            set(value);
            AppSettings.Save();
        }
    }
}
