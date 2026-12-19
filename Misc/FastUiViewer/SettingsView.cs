using System.Globalization;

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
    private bool TextureSizeOpen;
    private bool ShadowQualityOpen;
    private bool SamplesOpen;

    public void Build(Ui ui)
    {
        using var pane = ui.Node().Expand().AlignContentX(0.5f).Enter();
        ui.DrawBackground(Theme.AppSoft);

        using var column = ui.Node().Width(440).ExpandHeight().FlowDir(Axis.Y).PaddingY(12).PaddingRight(20).Gap(14).ScrollY().Enter();

        using (Sidebar.Section(ui, "EXPLORER"))
        {
            Toggle(ui, "Open explorer on start", AppSettings.OpenExplorerOnStart, static v => AppSettings.OpenExplorerOnStart = v);
        }

        using (Sidebar.Section(ui, "QUICK FILE PREVIEW"))
        {
            Toggle(ui, "Preview files after selecting", AppSettings.QuickFilePreview, static v => AppSettings.QuickFilePreview = v);
            Toggle(ui, "Auto play sounds", AppSettings.AutoPlaySounds, static v => AppSettings.AutoPlaySounds = v);
        }

        using (Sidebar.Section(ui, "VIDEO"))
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

        using (Sidebar.Section(ui, "TEXT VIEWER"))
        {
            var fontSize = AppSettings.TextViewerFontSize;
            FontSizeSlider.Build(ui);

            if (AppSettings.TextViewerFontSize != fontSize)
            {
                CodeView.SetFontSize(AppSettings.TextViewerFontSize, ui.Scale, CodeView.Font.Atlas);
            }
        }

        using (Sidebar.Section(ui, "CAMERA"))
        {
            for (var i = 0; i < CameraSliders.Length; i++)
            {
                using var id = ui.PushId(i);
                CameraSliders[i].Build(ui);
            }

            Toggle(ui, "Smooth camera", AppSettings.SmoothCamera, static v => AppSettings.SmoothCamera = v);
        }

        using (Sidebar.Section(ui, "AUDIO"))
        {
            VolumeSlider.Build(ui);
        }

        using (Sidebar.Section(ui, "RECENT FILES"))
        {
            if (Sidebar.Button(ui, "Clear recent files"))
            {
                AppSettings.ClearRecentFiles();
            }
        }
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
