using System.Collections.Concurrent;
using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using SkiaSharp;
using ValvePak;
using ValveResourceFormat;
using ValveResourceFormat.Blocks;
using ValveResourceFormat.IO;
using ValveResourceFormat.NavMesh;
using ValveResourceFormat.Particles;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.ResourceTypes.GenericData.CS2;

namespace FastUi;

/// <summary>
/// Source 2 Viewer on FastUi: custom title bar, tab strip and status bar around package and console tabs.
/// </summary>
internal sealed partial class ViewerApp : UiApp
{
    private const string DefaultPackage = @"C:\Program Files (x86)\Steam\steamapps\common\Counter-Strike Global Offensive\game\csgo\pak01_dir.vpk";

    private const float TitleBarHeight = 48;
    private const float CaptionButtonWidth = 46;
    private const float TabStripHeight = 32;
    private const float TabRadius = 7;

    /// <summary>Tab corner radius in framebuffer pixels, for <see cref="FillTabBottom"/>.</summary>
    private static float TabRadiusPixels;

    /// <summary>Squares the lower corners of the selected tab and curves them out so it flows into the content below.</summary>
    private static readonly Action<RectI, DrawList> FillTabBottom = static (rect, list) =>
    {
        list.Rect(rect.X, rect.Y + (rect.Height / 2), rect.Width, rect.Height - (rect.Height / 2), Theme.AppMiddle);

        var size = (int)MathF.Ceiling(TabRadiusPixels);
        var top = rect.Bottom - size;
        list.OutsideCircle(new RectI(rect.X - size, top, size, size), rect.X - TabRadiusPixels, rect.Bottom - TabRadiusPixels, Theme.AppMiddle, TabRadiusPixels);
        list.OutsideCircle(new RectI(rect.Right, top, size, size), rect.Right + TabRadiusPixels, rect.Bottom - TabRadiusPixels, Theme.AppMiddle, TabRadiusPixels);
    };
    private const float MenuIconSize = 24;
    private const float TabIconSize = 20;
    private const float TabWidth = 200;

    // The tab the status line was made for, so it is not rebuilt every frame
    private Tab? StatusTab;

    private readonly Dialog AboutDialog = new();
    private readonly List<ExportView> Exports = [];
    private string StatusLine = string.Empty;

    private const string MinimizeSvg = """<svg viewBox="0 0 10 10"><path d="M0 5.5H10" stroke="white"/></svg>""";
    private const string MaximizeSvg = """<svg viewBox="0 0 10 10"><rect x="0.5" y="0.5" width="9" height="9" stroke="white" fill="none"/></svg>""";
    private const string RestoreSvg = """<svg viewBox="0 0 10 10"><rect x="0.5" y="2.5" width="7" height="7" stroke="white" fill="none"/><path d="M2.5 2.5V0.5H9.5V7.5H7.5" stroke="white" fill="none"/></svg>""";
    private const string ChevronRightSvg = """<svg viewBox="0 0 10 10"><path d="M3.5 1.5L7 5L3.5 8.5" stroke="white" stroke-width="1.2" fill="none"/></svg>""";
    private const string CheckSvg = """<svg viewBox="0 0 12 12"><path d="M2.5 6.2L5 8.6L9.5 3.6" stroke="white" stroke-width="1.6" fill="none"/></svg>""";
    private const string ChevronDownSvg = """<svg viewBox="0 0 10 10"><path d="M1.5 3.5L5 7L8.5 3.5" stroke="white" stroke-width="1.2" fill="none"/></svg>""";
    private const string CloseSvg = """<svg viewBox="0 0 10 10"><path d="M0 0L10 10M10 0L0 10" stroke="white"/></svg>""";

    private sealed class Tab(string title, string icon, bool isExtensionIcon)
    {
        public string Title => Package?.Title ?? title;
        public string Icon => icon;
        public bool IsExtensionIcon => isExtensionIcon;
        public PackageTree? Package { get; init; }
        public PackageView? View { get; set; }
        public FileView? File { get; init; }
        public ExplorerView? Explorer { get; init; }
        public SettingsView? Settings { get; init; }
        public bool IsWelcome { get; init; }
        public TextPane? Text { get; init; }

        /// <summary>Package a file tab was opened from, for exporting it.</summary>
        public PackageTree? Owner { get; init; }

        /// <summary>Whether opening a signed package for editing was confirmed or not needed.</summary>
        public bool CheckedSignature { get; set; }

        /// <summary>Whether the question about editing a signed package was asked, for its answer to come.</summary>
        public bool AskedSignature { get; set; }

        public bool IsConsole => Package == null && File == null && Explorer == null && Settings == null && !IsWelcome && Text == null;
    }

    private static readonly (string Keys, string Action)[] KeyHints =
    [
        ("Ctrl+F", "Find"),
        ("Ctrl+O", "Open"),
        ("Ctrl+W", "Close tab"),
        ("Ctrl+Q", "Close all tabs"),
        ("Ctrl+E", "Close tabs right"),
    ];

    // Key hints of the viewer in the selected tab, shown in the status bar in place of the app hints
    private static readonly (string Keys, string Action)[] TextureKeyHints =
    [
        ("Arrows", "Pan"),
        ("Scroll", "Zoom"),
        ("Ctrl+Scroll", "Pan H"),
        ("Shift+Scroll", "Pan V"),
        ("Ctrl+0", "Reset zoom"),
        ("Ctrl+\u00B1", "Zoom"),
        ("Ctrl+C", "Copy"),
        ("Ctrl+S", "Save"),
        ("F11", "Fullscreen"),
    ];

    private static readonly (string Keys, string Action)[] SceneKeyHints =
    [
        ("WASD", "Move"),
        ("Q/Z", "Up/Down"),
        ("Z", "Mouselook"),
        ("Alt", "Orbit"),
        ("Shift", "Pan"),
        ("Click", "Select"),
    ];

    private static readonly (string Keys, string Action)[] WorldKeyHints =
    [
        ("Q/Z", "Up/Down"),
        ("X", "Walk"),
        ("Alt", "Orbit"),
        ("Shift", "Pan"),
        ("Click", "Select"),
        ("Dbl-click", "Details"),
    ];

    private static readonly (string Keys, string Action)[] MaterialKeyHints = [("Drag", "Orbit"), ("Shift", "Pan"), ("Scroll", "Zoom")];
    private static readonly (string Keys, string Action)[] GraphKeyHints =
    [
        ("Drag", "Pan"),
        ("Scroll", "Zoom"),
        ("Shift+Click", "Multi-select"),
        ("Ctrl+Drag", "Move connected"),
        ("Right click", "Menu"),
        ("Ctrl+0", "Fit"),
    ];

    private static readonly (string Keys, string Action)[] SoundKeyHints =
    [
        ("Space", "Play/Pause"),
        ("Left/Right", "Seek"),
        ("Up/Down", "Volume"),
        ("Home/End", "Jump"),
    ];

    private static readonly (string Icon, string Label)[] MenuItems =
    [
        ("Folder", "File"),
        ("Explorer", "Explorer"),
        ("Find", "Find"),
        ("Settings", "Settings"),
        ("About", "About"),
    ];

    private static readonly MenuItem[] LogoMenuItems = [new("Website"), new("Settings"), new("About")];
    private static readonly int[] LogoMenuCommands = [SystemMenu.Website, SystemMenu.Settings, SystemMenu.About];

    private static readonly MenuItem[] FileMenuItems =
    [
        new("Open", "Ctrl+O"),
        MenuItem.Separator,
        new("Install app"),
        new("Create VPK"),
        new("Create VPK from folder"),
        new("Edit VPK"),
        MenuItem.Separator,
        new("Open welcome screen"),
#if DEBUG
        new("Validate shaders"),
#endif
        new("Close all tabs", "Ctrl+Q"),
        new("Exit"),
    ];

    private static readonly MenuItem[] TabMenuItems =
    [
        new("Close tab", "Ctrl+W"),
        new("Close all other tabs"),
        new("Close all tabs", "Ctrl+Q"),
        new("Close all tabs to right", "Ctrl+E"),
        new("Close all tabs to left"),
        MenuItem.Separator,
        new("Copy path"),
        new("Copy URL"),
    ];

    // Files from a package can be exported, and scenes with sound muted
    private static readonly MenuItem[] FileTabMenuItems =
    [
        .. TabMenuItems,
        new("Export as is"),
        new("Decompile & export"),
    ];

    private static readonly MenuItem[] SoundTabMenuItems =
    [
        .. FileTabMenuItems,
        MenuItem.Separator,
        new("Mute tab"),
    ];

    private static readonly MenuItem[] MutedTabMenuItems =
    [
        .. FileTabMenuItems,
        MenuItem.Separator,
        new("Unmute tab"),
    ];

    private static readonly MenuItem[] ConsoleTabMenuItems =
    [
        new("Close all other tabs"),
        new("Close all tabs", "Ctrl+Q"),
        MenuItem.Separator,
        new("Clear console"),
    ];

    private readonly List<Tab> Tabs = [];
    private readonly PopupMenu FileMenu = new();
    private readonly PopupMenu TabMenu = new();
    private readonly PopupMenu LogoMenu = new();
    private RectI FileMenuButton;
    private int TabMenuIndex;
    private readonly List<Log.Line> ConsoleLines = [];

    /// <summary>Console lines there were when the console was last built, to follow lines added since.</summary>

    /// <summary>Work handed from other threads to run on the UI thread on the next build.</summary>
    private readonly ConcurrentQueue<Action> PendingActions = new();

    /// <summary>Closes the window once the saves started by closing it are done.</summary>
    private bool CloseWhenSaved;

    /// <summary>Whether closing the window waits for answers about unsaved packages.</summary>
    private bool AskingToClose;

    /// <summary>Whether every unsaved package was answered for, so the window closes without asking again.</summary>
    private bool CloseConfirmed;

    /// <summary>
    /// Packages of closed tabs, which file tabs and render threads may still read. They keep their file open until
    /// collected, so saving over that file disposes them first.
    /// </summary>
    private readonly List<(string Path, WeakReference<Package> Package)> ClosedPackages = [];
    private Font Font = null!;
    private Font SmallFont = null!;
    private string? StartFolder;
    private string? StartFile;
    private string? StartFind;
    private bool StartInExplorer;
    private IconSet Icons = null!;
    private int SelectedTab;

    /// <summary>The tab whose game the taskbar button shows.</summary>
    private Tab? BadgedTab;
    private bool StartInGrid;
    private bool ReportedLoad;
    private Ui? Ui;

    /// <summary>Whether the setup that needs the window ran, on the first build.</summary>
    private bool WindowAttached;

    /// <summary>Export progress shown on the taskbar button, or null for none.</summary>
    private float? ShownProgress;
    private readonly List<RenderThread> RenderThreads = [];

    /// <summary>Render thread set up ahead of time, so opening a renderer tab skips context and renderer setup.</summary>
    private RenderThread? SpareRenderThread;
    private Action Wake = null!;

    public override string Title => "Source 2 Viewer";

    public override string AppId => "FastUiViewer";

    public override uint ClearColor => Theme.App;

    public override (int X, int Y, int Width, int Height)? WindowBounds => AppSettings.WindowBounds.Width > 0 ? AppSettings.WindowBounds : null;

    public override bool WindowMaximized => AppSettings.WindowMaximized;

    public override void SaveWindowPlacement((int X, int Y, int Width, int Height) bounds, bool maximized)
    {
        if (bounds.Width > 0)
        {
            AppSettings.WindowBounds = bounds;
        }

        AppSettings.WindowMaximized = maximized;
        AppSettings.Save();
    }

    /// <summary>Follows the system when the theme setting does.</summary>
    public override void SystemThemeChanged()
    {
        if (Theme.WantsLight(AppSettings.Theme) != Theme.IsLight)
        {
            Theme.Apply(!Theme.IsLight);
            Icons.SetLight(Theme.IsLight);
        }
    }

    public override bool CustomTitleBar => true;

    public override uint WindowBorderColor => Theme.Border;
    public override bool IsReady => Tabs.TrueForAll(static tab => IsTabReady(tab)) && Exports.TrueForAll(static export => export.IsReady);

    private static bool IsTabReady(Tab tab)
    {
        // A loaded package gets its view, and with it the start selection, on the next build
        if (tab.Package != null && (!tab.Package.Done || (tab.Package.Error == null && tab.View == null)))
        {
            return false;
        }

        return (tab.Explorer == null || tab.Explorer.IsReady) && (tab.File == null || tab.File.IsReady) && (tab.View == null || tab.View.IsReady) && (tab.Text == null || tab.Text.IsReady);
    }

    public override void Prepare(IReadOnlyList<string> args, Action wake)
    {
        Wake = wake;
        Log.Wake = wake;
        Log.CaptureConsole();
        string? path = null;

        for (var i = 0; i < args.Count; i++)
        {
#if DEBUG
            if (i == 0 && args[i] == "validate_shaders")
            {
                ValidateShadersOnStart = true;
                continue;
            }

            if (ParseAutomationArgument(args[i]))
            {
                continue;
            }
#endif

            if (args[i] == "--grid")
            {
                StartInGrid = true;
            }
            else if (args[i] == "--folder" && i + 1 < args.Count)
            {
                StartFolder = args[++i];
            }
            else if (args[i] == "--find" && i + 1 < args.Count)
            {
                StartFind = args[++i];
            }
            else if (args[i] == "--open" && i + 1 < args.Count)
            {
                StartFile = args[++i];
            }
            else
            {
                path = args[i];
            }
        }

        Tabs.Add(new Tab("Console", "Log", isExtensionIcon: false));

        // Test runs that name a file or folder without a package use the default one
        if (path == null && StartFile == null && StartFolder == null && StartFind == null)
        {
            StartInExplorer = AppSettings.OpenExplorerOnStart;

            if (AppSettings.IsFirstStartup)
            {
                ShowWelcome();

                // Saved so the welcome page shows only once
                AppSettings.Save();
            }

            return;
        }

        OpenFromDisk(path ?? DefaultPackage);
    }

    public override void Initialize(Ui ui, Font font)
    {
        Ui = ui;
        Font = font;
        ui.WindowMinimized += () => RenderView.HideUnbuilt(ui, all: true);
        // 9 pt, as Source 2 Viewer's controls panel
        SmallFont = new Font(SystemFonts.Find(FontStyle.Regular), (int)MathF.Round(12 * ui.Scale), font.Atlas);
        SmallFont.Prewarm();
        Sidebar.SmallFont = SmallFont;
        Sidebar.BodyFont = font;
        Theme.Apply(Theme.WantsLight(AppSettings.Theme));
#if DEBUG
        // An automated window opens what it is told to, so files the user opens go to another window
        if (AutomationPort != 0)
        {
            StartAutomation();
        }
        else
#endif
        {
            Ipc.Listen(OpenForwarded);
            UpdateCheck.StartIfDue(Wake);
        }
        Icons = new IconSet(font.Atlas);
        Icons.SetLight(Theme.IsLight);
        Sidebar.Icons = Icons;
        CodeView.SetFontSize(AppSettings.TextViewerFontSize, ui.Scale, font.Atlas);
        Icons.Register("CaptionMinimize", MinimizeSvg);
        Icons.Register("CaptionMaximize", MaximizeSvg);
        Icons.Register("CaptionRestore", RestoreSvg);
        Icons.Register("CaptionClose", CloseSvg);
        Icons.Register("ChevronRight", ChevronRightSvg);
        Icons.Register("ChevronDown", ChevronDownSvg);
        Icons.Register("Check", CheckSvg);

        if (StartInExplorer)
        {
            ShowExplorer();
        }
    }

    /// <summary>Opens the files a later launch handed over, and brings the window to the front.</summary>
    private void OpenForwarded(string[] paths)
    {
        PendingActions.Enqueue(() =>
        {
            foreach (var path in paths)
            {
                OpenFromDisk(path);
            }

            Ui!.Window.Activate();
        });
        Wake();
    }

    public override void Build(Ui ui)
    {
#if DEBUG
        var start = Stopwatch.GetTimestamp();
        BuildFrame(ui);
        var elapsed = Stopwatch.GetElapsedTime(start);

        // Every window waits on this thread, so a slow build is usually work that belongs on another thread
        if (elapsed.TotalMilliseconds > 250)
        {
            Log.Warn(nameof(ViewerApp), string.Create(CultureInfo.InvariantCulture, $"Building the UI took {elapsed.TotalMilliseconds:0} ms"));
        }
#else
        BuildFrame(ui);
#endif
    }

    private void BuildFrame(Ui ui)
    {
        // The window is only attached to the UI after Initialize
        if (!WindowAttached)
        {
            WindowAttached = true;

            // Windows takes the icon from the executable
            if (!OperatingSystem.IsWindows())
            {
                const int IconSize = 128;
                using var logo = SvgRasterizer.Record(typeof(ViewerApp).Assembly.GetManifestResourceStream("Icons/Logo.svg")!);
                ui.Window.SetIcon(SvgRasterizer.Rasterize(logo, IconSize), IconSize);
            }

            SystemMenu.Install(ui.Window.NativeHandle, OnSystemMenuCommand);
            ui.Window.SetVerticalSync(AppSettings.VerticalSync);

#if DEBUG
            if (ValidateShadersOnStart)
            {
                ValidateShaders(exitWhenDone: true);
            }
#endif
        }

#if DEBUG
        if (ExitRequested)
        {
            ui.Window.Close();
        }

        if (Automation != null)
        {
            RunAfterFrameActions();
            FastUi.Automation.ControlProbe.BeginFrame();
        }
#endif

        ui.SetFont(Font);
        ui.SetTextColor(Theme.Contrast);
        ui.FocusRingColor = Theme.Accent;
        ui.CurrentNode.FlowDir(Axis.Y);
        HandleTabSwitchKeys(ui);

        if (RenderView.FullscreenView is { } fullscreen)
        {
            using (ui.Node().Expand().Enter())
            {
                fullscreen.Build(ui);
            }

            HandleShortcuts(ui);
            DrainRenderThreads();
            return;
        }

        BuildTitleBar(ui);
        BuildTabStrip(ui);

        using (ui.Node().Expand().Enter())
        {
            ui.DrawBackground(Theme.AppMiddle);
            BuildTabContent(ui, Tabs[SelectedTab]);
            UpdateTaskbarBadge(ui, Tabs[SelectedTab]);
        }

        SceneView.SuspendHiddenSound(ui);
        RenderView.HideUnbuilt(ui);

        BuildStatusBar(ui);
        DisposeClosedExports();
        UpdateTaskbarProgress(ui);

        BuildMenus(ui);
        HandleShortcuts(ui);
        DrainRenderThreads();
    }

    private void BuildMenus(Ui ui)
    {
        var pickedFile = FileMenu.Build(ui, FileMenuItems, FileMenuButton);

        if (pickedFile >= 0 && FileMenuItems[pickedFile].Label is { } fileItem)
        {
            HandleFileMenu(ui, fileItem);
        }

        var pickedLogo = LogoMenu.Build(ui, LogoMenuItems);

        if (pickedLogo >= 0)
        {
            OnSystemMenuCommand(LogoMenuCommands[pickedLogo]);
        }

        var index = TabMenuIndex;
        var items = TabMenuItemsFor(Tabs[Math.Min(index, Tabs.Count - 1)]);
        var picked = TabMenu.Build(ui, items);

        if (picked >= 0 && items[picked].Label is { } label)
        {
            HandleTabMenu(ui, label, index);
        }
    }

    private void HandleFileMenu(Ui ui, string label)
    {
        switch (label)
        {
            case "Open":
                ShowOpenDialog(ui);
                break;
            case "Install app":
                InstallApp();
                break;
            case "Create VPK":
                CreatePackageEditor(null);
                break;
            case "Create VPK from folder":
                FileDialog.PickFolders(ui.Window.Handle, "Choose which folder to pack into a VPK", multiple: false, folders => CreatePackageEditor(folders[0]));
                break;
            case "Edit VPK":
                FileDialog.OpenPackage(ui.Window.Handle, path => OpenPackageEditor(path, Tabs.Count));
                break;
            case "Open welcome screen":
                ShowWelcome();
                break;
#if DEBUG
            case "Validate shaders":
                ValidateShaders();
                break;
#endif
            case "Close all tabs":
                CloseTabs(1, Tabs.Count);
                break;
            case "Exit":
                ui.Window.Close();
                break;
        }
    }

    private static MenuItem[] TabMenuItemsFor(Tab tab)
    {
        if (tab.IsConsole)
        {
            return ConsoleTabMenuItems;
        }

        if (tab.File?.Viewer is SceneView { HasSound: true } scene)
        {
            return scene.Muted ? MutedTabMenuItems : SoundTabMenuItems;
        }

        return tab.Owner != null ? FileTabMenuItems : TabMenuItems;
    }

    private void HandleTabMenu(Ui ui, string label, int index)
    {
        var tab = Tabs[index];

        switch (label)
        {
            case "Close tab":
                RequestCloseTab(index);
                break;
            case "Close all other tabs":
                CloseTabs(index + 1, Tabs.Count);
                CloseTabs(1, index);
                break;
            case "Close all tabs":
                CloseTabs(1, Tabs.Count);
                break;
            case "Close all tabs to right":
                CloseTabs(index + 1, Tabs.Count);
                break;
            case "Close all tabs to left":
                CloseTabs(1, index);
                break;
            case "Copy path":
                Clipboard.SetText(TabPath(tab));
                break;
            case "Copy URL":
                Clipboard.SetText(TabUrl(tab));
                break;
            case "Export as is":
                ExportEntry(tab.Owner!, tab.File!.Entry!, false);
                break;
            case "Decompile & export":
                ExportEntry(tab.Owner!, tab.File!.Entry!, true);
                break;
            case "Mute tab" or "Unmute tab":
                var scene = (SceneView)tab.File!.Viewer!;
                scene.Muted = !scene.Muted;
                break;
            case "Clear console":
                ConsoleLines.Clear();
                break;
        }
    }

    /// <summary>Switches tabs with Ctrl+PageUp and Ctrl+PageDown, before lists and sliders read the Page keys.</summary>
    private void HandleTabSwitchKeys(Ui ui)
    {
        var input = ui.Input;

        if (SceneView.HasCapturedKeys(ui) || (!input.CtrlPressed(UiKey.PageUp) && !input.CtrlPressed(UiKey.PageDown)))
        {
            return;
        }

        var step = input.Take(UiKey.PageUp) ? -1 : 1;
        input.Take(UiKey.PageDown);
        SelectedTab = (SelectedTab + step + Tabs.Count) % Tabs.Count;
    }

    private void HandleShortcuts(Ui ui)
    {
        var input = ui.Input;

        foreach (var path in input.Dropped)
        {
            OpenFromDisk(path);
        }

        // Walking holds Ctrl to crouch, so a captured view keeps every key
        if (SceneView.HasCapturedKeys(ui))
        {
            return;
        }

        if (input.CtrlPressed(UiKey.Tab))
        {
            var step = input.Shift ? -1 : 1;
            SelectedTab = (SelectedTab + step + Tabs.Count) % Tabs.Count;
        }
        else if (input.CtrlPressed(UiKey.O))
        {
            ShowOpenDialog(ui);
        }
        else if (input.CtrlPressed(UiKey.F))
        {
            ShowFind();
        }
        else if ((input.CtrlPressed(UiKey.W) || input.CtrlPressed(UiKey.F4)) && SelectedTab > 0)
        {
            RequestCloseTab(SelectedTab);
        }
        else if (input.CtrlPressed(UiKey.Q))
        {
            CloseTabs(1, Tabs.Count);
        }
        else if (input.CtrlPressed(UiKey.E))
        {
            CloseTabs(SelectedTab + 1, Tabs.Count);
        }
        else if (input.CtrlPressed(UiKey.R) || (!ui.TextFocused && input.Keys.Contains(UiKey.F5)))
        {
            ReopenTab(SelectedTab);
        }
        else if (input.CtrlPressed(UiKey.S) && Tabs[SelectedTab].Package is { IsEditing: true } edited && (edited.HasUnsavedChanges || edited.FileOnDisk == null))
        {
            SavePackage(edited, saveAs: false, closeAfter: false);
        }
    }

    /// <summary>Closes a file tab and opens its file again in the same place, to pick up changes on disk.</summary>
    private void ReopenTab(int index)
    {
        var tab = Tabs[index];

        if (tab.File is not { } file)
        {
            return;
        }

        CloseTab(index);

        if (tab.Owner is { } owner && file.Entry is { } entry)
        {
            OpenEntry(owner, entry);
        }
        else
        {
            OpenFromDisk(file.Path);
        }

        // Opening adds the tab at the end, so move it back
        var reopened = Tabs[^1];
        Tabs.RemoveAt(Tabs.Count - 1);
        Tabs.Insert(index, reopened);
        SelectedTab = index;
    }

    /// <summary>Opens Find in the selected package, or in the first one when a file tab is selected.</summary>
    private void ShowFind()
    {
        var tab = Tabs[SelectedTab].View != null ? Tabs[SelectedTab] : Tabs.Find(static tab => tab.View != null);

        if (tab == null)
        {
            return;
        }

        SelectedTab = Tabs.IndexOf(tab);
        tab.View!.ShowFind();
    }

    private const string MapDecompileWarning = """
        Decompiling Source2 maps is a difficult process, as such the output will be messy and imperfect, and will not resemble how
        real .vmap files are made!

        - Models will be merged by material across the map.
        - Parts of the skybox mesh might be missing.
        - The collision of the map will be merged into one mesh using special materials.
        - The map will lack lightmap resolution volumes.
        - Hammer meshes will be triangulated.

        It is NOT ADVISED to work on decompiled maps as your first map if you are new to mapping!
        """;

    private void ExportEntry(PackageTree package, PackageEntry entry, bool decompile)
    {
        if (decompile && entry.TypeName == "vmap_c")
        {
            MessageDialog.Confirm(MapDecompileWarning, "Decompile warning", () => AskExportPath(package, entry, decompile));
            return;
        }

        AskExportPath(package, entry, decompile);
    }

    private void AskExportPath(PackageTree package, PackageEntry entry, bool decompile)
    {
        var owner = Ui!.Window.Handle;
        var name = Exporter.SuggestedName(entry, decompile);

        void Export(string path)
        {
            SelectedTab = 0;
            Exporter.Start(package.Package!, package.Path, entry, path, decompile, line => Log.Info(nameof(Exporter), line));
        }

        if (decompile && Exporter.DecompileTypes(entry) is { } types)
        {
            FileDialog.Save(owner, name, types, Export);
        }
        else
        {
            FileDialog.Save(owner, name, Export);
        }
    }

    /// <summary>Writes a file to the temp folder and opens it with the app the system associates with it.</summary>
    private void OpenWithDefaultApp(PackageTree package, PackageEntry entry)
    {
        var path = Path.Combine(Path.GetTempPath(), $"Source 2 Viewer - {Path.GetFileName(package.Path)} - {entry.GetFileName()}");

        try
        {
            package.Package!.ReadEntry(entry, out var output, validateCrc: entry.CRC32 > 0);
            File.WriteAllBytes(path, output);
            Shell.OpenPath(path);
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error(nameof(ViewerApp), $"Failed to open {entry.GetFullPath()}: {e.Message}");
            SelectedTab = 0;
        }
    }

    /// <summary>Opens a tab to export the files of a folder and its subfolders.</summary>
    private void ExportFolder(PackageTree package, PackageFolder folder, bool decompile)
    {
        var entries = new List<PackageEntry>();
        folder.CollectFiles(entries);
        var name = folder.Parent == null ? Path.GetFileName(package.Path) : folder.FullPath;
        ExportEntries(package, entries, name, decompile);
    }

    /// <summary>Exports files of a package in Source 2 Viewer's windows, which ask for the folder to save them to.</summary>
    [SuppressMessage("Reliability", "CA2000:Dispose objects before losing scope", Justification = "The export view owns the export and is disposed once its windows close")]
    private void ExportEntries(PackageTree package, List<PackageEntry> entries, string name, bool decompile)
    {
        if (entries.Count == 0)
        {
            Log.Info(nameof(ViewerApp), "There are no files to export in " + name);
            SelectedTab = 0;
            return;
        }

        var export = new FolderExport(package.Package!, package.Path, entries, decompile, Wake);
        var view = new ExportView(export)
        {
            Owner = Ui!.Window.Handle,
        };

        Exports.Add(view);
        view.Start();
    }

    /// <summary>Shows how far the running export is on the taskbar button.</summary>
    private void UpdateTaskbarProgress(Ui ui)
    {
        var progress = Exports.Find(static export => !export.IsReady)?.Progress;

        if (progress != ShownProgress)
        {
            ShownProgress = progress;
            ui.Window.SetProgress(progress);
        }
    }

    /// <summary>Disposes exports whose windows were closed, which cancels the ones still running.</summary>
    private void DisposeClosedExports()
    {
        for (var i = Exports.Count - 1; i >= 0; i--)
        {
            if (!Exports[i].IsOpen)
            {
                Exports[i].Dispose();
                Exports.RemoveAt(i);
            }
        }
    }

    private void ShowOpenDialog(Ui ui) => FileDialog.Open(ui.Window.Handle, OpenFromDisk);

    /// <summary>Installs or registers the app, then restarts into the installed copy or reports the registration.</summary>
    private void InstallApp()
    {
        if (!OperatingSystem.IsWindows())
        {
            Task.Run(() =>
            {
                try
                {
                    DesktopEntry.Install(AppId);
                    AppHost.Post(ReportRegistered);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    AppHost.Post(() => ReportInstallFailed(e));
                }
            });
            return;
        }

        try
        {
            if (AppInstaller.Install())
            {
                Process.Start(new ProcessStartInfo(AppInstaller.InstallPath) { UseShellExecute = false })?.Dispose();
                Ui!.Window.Close();
                return;
            }

            ReportRegistered();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            ReportInstallFailed(e);
        }
    }

    private static void ReportRegistered()
        => MessageDialog.Info("Registered .vpk file association as well as \"vpk:\" protocol link handling.", "File association registered");

    private static void ReportInstallFailed(Exception error) => MessageDialog.Error("Install failed: " + error.Message, "Install app");

#if DEBUG
    /// <summary>Compiles every renderer shader on a render thread of its own, logging to the console.</summary>
    /// <param name="exitWhenDone">Whether to close the app once finished, for the validate_shaders argument.</param>
    private void ValidateShaders(bool exitWhenDone = false)
    {
        SelectedTab = 0;
        // Console output is logged too, and also reaches the terminal that ran validate_shaders
        Action<string> log = exitWhenDone ? Console.WriteLine : line => Log.Info(nameof(ShaderValidation), line);
        var validation = new ShaderValidation(StartRenderThread(), log)
        {
            Finished = exitWhenDone ? RequestExit : null,
        };
        validation.Start();
    }

    /// <summary>Set by the validate_shaders argument to run the validation and exit, as Source 2 Viewer does.</summary>
    private bool ValidateShadersOnStart;
    private volatile bool ExitRequested;

    /// <summary>Closes the app at the next build, from any thread.</summary>
    private void RequestExit()
    {
        ExitRequested = true;
        Wake();
    }
#endif

    /// <summary>Badges the taskbar button with the game the selected tab's file comes from, as Source 2 Viewer does.</summary>
    private void UpdateTaskbarBadge(Ui ui, Tab tab)
    {
        if (tab == BadgedTab)
        {
            return;
        }

        BadgedTab = tab;
        var path = tab.Package?.Path ?? tab.Owner?.Path ?? tab.File?.Path;
        var appId = path != null ? GameIcons.FindAppId(path) : 0;
        TaskbarOverlay.Show(ui.Window.NativeHandle, appId);
    }

    private void ShowSettings() => ShowTab(static tab => tab.Settings != null, static () => new Tab("Settings", "Settings", isExtensionIcon: false) { Settings = new SettingsView() });

    private void ShowAbout() => AboutDialog.Open("About", AboutView.DialogWidth, AboutView.DialogHeight, BuildAbout);

    private void BuildAbout(Ui ui)
    {
        if (AboutView.Build(ui, Wake))
        {
            AboutDialog.Close();
            ShowText("Third-party licenses", "About", AboutView.ReadLicenses);
        }
    }

    /// <summary>Runs a command picked from the window menu, which Windows reports while it pumps messages.</summary>
    private void OnSystemMenuCommand(int command)
    {
        PendingActions.Enqueue(command switch
        {
            SystemMenu.Website => static () => Shell.OpenUrl(AboutView.WebsiteUrl),
            SystemMenu.Settings => ShowSettings,
            _ => ShowAbout,
        });
        Wake();
    }

    private void ShowWelcome() => ShowTab(static tab => tab.IsWelcome, static () => new Tab("Welcome", "WelcomeScreen", isExtensionIcon: false) { IsWelcome = true });

    private void ShowExplorer() => ShowTab(static tab => tab.Explorer != null, () => new Tab("Explorer", "Explorer", isExtensionIcon: false) { Explorer = new ExplorerView(Icons, Wake) { OpenFile = OpenFromDisk } });

    /// <summary>Selects the tab of a page that is shown once, opening it first if needed.</summary>
    private void ShowTab(Predicate<Tab> match, Func<Tab> create)
    {
        var index = Tabs.FindIndex(match);

        if (index < 0)
        {
            Tabs.Add(create());
            index = Tabs.Count - 1;
        }

        SelectedTab = index;
    }

    /// <summary>Opens a package or a file from disk in a tab, or selects its tab if it is open.</summary>
    private void OpenFromDisk(string path)
    {
        string? entryPath = null;

        // A vpk: link names a file in a package; nested packages open the outer one
        if (VpkLink.IsVpkLink(path))
        {
            var (packagePaths, innerPath) = VpkLink.Parse(path);

            if (packagePaths.Count == 0)
            {
                path = innerPath;
            }
            else
            {
                path = packagePaths[0];
                entryPath = packagePaths.Count == 1 ? innerPath : null;
            }
        }

        path = Path.GetFullPath(path);

        if (!File.Exists(path))
        {
            Log.Error(nameof(ViewerApp), "Not a file: " + path);
            return;
        }

        var index = Tabs.FindIndex(tab => string.Equals(TabPath(tab), path, StringComparison.OrdinalIgnoreCase));

        if (index < 0)
        {
            Log.Info(nameof(ViewerApp), "Opening " + path);
            var extension = Path.GetExtension(path);

            if (extension.Equals(".vpk", StringComparison.OrdinalIgnoreCase))
            {
                Tabs.Add(new Tab(Path.GetFileName(path), "vpk", isExtensionIcon: true) { Package = PackageTree.Load(path, Wake) });
            }
            else
            {
                Tabs.Add(new Tab(Path.GetFileName(path), extension.TrimStart('.'), isExtensionIcon: true) { File = CreateDiskFileView(path) });
            }

            index = Tabs.Count - 1;
        }

        SelectedTab = index;
        AppSettings.AddRecentFile(path);
        RefreshExplorers();

        if (entryPath == null || Tabs[index].Package is not { } package)
        {
            return;
        }

        if (package.Done && package.Package?.FindEntry(entryPath) is { } entry)
        {
            OpenEntry(package, entry);
        }
        else
        {
            package.StartEntry = entryPath;
        }
    }

    private void RefreshExplorers()
    {
        foreach (var tab in Tabs)
        {
            tab.Explorer?.RefreshRecent();
        }
    }

    private FileView CreateDiskFileView(string path) => new(path, Wake, resource => CreateViewer(resource, null, path, openFile: null))
    {
        CreateImageViewer = bitmap => CreateImageViewer(bitmap, null),
        CreateNavViewer = nav => CreateNavViewer(nav, null, path, inTab: true),
    };

    /// <summary>Path of the package or file a tab shows, empty for the console.</summary>
    private static string TabPath(Tab tab) => tab.Package?.Path ?? tab.File?.Path ?? string.Empty;

    /// <summary>The vpk: link to a file opened from a package, otherwise the tab's path made portable.</summary>
    private static string TabUrl(Tab tab)
    {
        if (tab.Owner is { } owner && tab.File?.Entry is { } entry)
        {
            return owner.GetLink(entry.GetFullPath());
        }

        return PackageTree.GetDisplayPath(TabPath(tab));
    }

    /// <summary>Closes tabs from <paramref name="start"/> up to but not including <paramref name="end"/>.</summary>
    private void CloseTabs(int start, int end)
    {
        for (var i = end - 1; i >= Math.Max(start, 1); i--)
        {
            RequestCloseTab(i);
        }
    }

    private RenderThread TakeRenderThread()
    {
        var thread = SpareRenderThread ?? StartRenderThread();
        SpareRenderThread = null;
        return thread;
    }

    private RenderThread StartRenderThread()
    {
        var thread = new RenderThread(Ui!.Window, Wake);
        RenderThreads.Add(thread);
        return thread;
    }

    /// <summary>Moves render thread messages to the console and destroys the contexts of threads that ended.</summary>
    private void DrainRenderThreads()
    {
        // Prepare the next thread once startup work is done, so it does not compete with the first frames
        if (SpareRenderThread == null && IsReady)
        {
            SpareRenderThread = StartRenderThread();
        }

        while (Log.TryTake(out var line))
        {
            ConsoleLines.Add(line);
        }

        while (PendingActions.TryDequeue(out var action))
        {
            action();
        }

        for (var i = RenderThreads.Count - 1; i >= 0; i--)
        {
            var thread = RenderThreads[i];

            if (thread.TryDispose())
            {
                RenderThreads.RemoveAt(i);
            }
        }
    }

    private AtlasImage Icon(Ui ui, string name, float size) => Icons.Get(name, (int)ui.Px(size));

    private void BuildTitleBar(Ui ui)
    {
        var bar = ui.Node().ExpandWidth().Height(TitleBarHeight).AlignContentY(0.5f);

        // A press that moves the window never reaches the UI, where it has to close an open menu
        ui.Window.CanDrag = bar.OnHover() && !ui.HasOverlay;

        if (bar.OnDoubleClick())
        {
            ui.Window.ToggleMaximize();
        }
        else if (bar.OnPress())
        {
            ui.Window.BeginMove();
        }

        using var scope = bar.Enter();
        var logo = ui.Node(TitleBarHeight + 4, TitleBarHeight).Image(Icon(ui, "Logo", 32));

        if (logo.OnPress())
        {
            OpenLogoMenu(ui, logo.Rect);
        }

        for (var i = 0; i < MenuItems.Length; i++)
        {
            var (icon, label) = MenuItems[i];
            using var id = ui.PushId(i);
            var item = ui.Node().Height(32).PaddingX(4).Gap(6).AlignContentY(0.5f);

            if (item.OnHover() || (i == 0 && FileMenu.IsOpen))
            {
                item.Background(Theme.AppSoft, 4);
            }

            // Tab reaches the menu buttons too, and Enter or Space opens the File menu at its first item
            var activatedByKey = item.Focusable() && ui.TakeActivation();
            var activated = item.OnClick() || activatedByKey;

            if (i == 0)
            {
                FileMenuButton = item.Rect;
            }

            if (activated)
            {
                switch (i)
                {
                    case 0:
                        ToggleFileMenu(item.Rect, activatedByKey);
                        break;
                    case 1:
                        ShowExplorer();
                        break;
                    case 2:
                        ShowFind();
                        break;
                    case 3:
                        ShowSettings();
                        break;
                    case 4:
                        ShowAbout();
                        break;
                }
            }

            using var itemScope = item.Enter();
            ui.Node(MenuIconSize, MenuIconSize).Image(Icon(ui, icon, MenuIconSize));
            ui.Text(label);
        }

        ui.Node().ExpandWidth().Height(1);

        if (CaptionButton(ui, "Discord", 16, Theme.ControlBoxHighlight))
        {
            Shell.OpenUrl(AboutView.DiscordUrl);
        }

        if (CaptionButton(ui, "CaptionMinimize", 10, Theme.ControlBoxHighlight))
        {
            ui.Window.Minimize();
        }

        if (CaptionButton(ui, ui.Window.IsMaximized ? "CaptionRestore" : "CaptionMaximize", 10, Theme.ControlBoxHighlight))
        {
            ui.Window.ToggleMaximize();
        }

        if (CaptionButton(ui, "CaptionClose", 10, Theme.ControlBoxHighlightClose))
        {
            ui.Window.Close();
        }
    }

    /// <summary>Opens the window menu on Windows, and elsewhere a menu with the commands this app adds to it.</summary>
    private void OpenLogoMenu(Ui ui, RectI logo)
    {
        if (OperatingSystem.IsWindows())
        {
            // The menu runs its own message loop, which draws frames
            AppHost.Post(() => SystemMenu.Open(ui.Window.NativeHandle, logo.X, logo.Bottom));
        }
        else
        {
            LogoMenu.Open(new Vector2(logo.X, logo.Bottom + 2));
        }
    }

    private void ToggleFileMenu(RectI button, bool fromKeyboard)
    {
        if (FileMenu.IsOpen)
        {
            FileMenu.Close();
            return;
        }

        FileMenu.Open(new Vector2(button.X, button.Bottom + 2), highlightFirst: fromKeyboard);
    }

    private bool CaptionButton(Ui ui, string icon, float iconSize, uint hoverColor)
    {
        var button = ui.Node(CaptionButtonWidth, TitleBarHeight);

        // The window glyphs are white strokes, tinted to the text colour; other icons keep their colours
        if (icon.StartsWith("Caption", StringComparison.Ordinal))
        {
            button.Image(Icon(ui, icon, iconSize), Theme.Contrast);
        }
        else
        {
            button.Image(Icon(ui, icon, iconSize));
        }

        if (button.OnHover())
        {
            button.Background(hoverColor);
        }

        return button.OnClick();
    }

    private void BuildTabStrip(Ui ui)
    {
        TabRadiusPixels = ui.Px(TabRadius);
        using var strip = ui.Node().ExpandWidth().Height(TabStripHeight).PaddingX(4).Gap(2).AlignContentY(1).Enter();

        for (var i = 0; i < Tabs.Count; i++)
        {
            var tab = Tabs[i];
            var selected = i == SelectedTab;
            var node = ui.Node().Width(TabWidth).Height(TabStripHeight - 2).PaddingLeft(10).PaddingRight(8).Gap(8).AlignContentY(0.5f);

            if (selected)
            {
                node.Background(Theme.AppMiddle, TabRadius).OnDraw(FillTabBottom);
            }
            else if (node.OnHover())
            {
                node.Background(Theme.HoverAccent, TabRadius);
            }

            if (node.OnPress())
            {
                SelectedTab = i;
            }

            if (i > 0 && node.OnHover() && ui.Input.MiddlePressed)
            {
                RequestCloseTab(i);
                break;
            }

            if (i > 0 && node.OnRightClick())
            {
                TabMenuIndex = i;
                TabMenu.Open(new Vector2(ui.Input.MouseX, ui.Input.MouseY));
            }

            using var scope = node.Enter();
            var iconPixels = (int)ui.Px(TabIconSize);
            var icon = tab.IsExtensionIcon ? Icons.ForExtension(tab.Icon, iconPixels) : Icons.Get(tab.Icon, iconPixels);
            ui.Node(TabIconSize, TabIconSize).Image(icon);

            using (ui.Node().ExpandWidth().Height(TabStripHeight - 2).Clip().AlignContentY(0.5f).Enter())
            {
                ui.Text(tab.Title).TextColor(selected ? Theme.Contrast : Theme.ContrastSoft);
            }

            // The console tab can never be closed
            if (i == 0)
            {
                continue;
            }

            var close = ui.Node(20, 20).Image(Icon(ui, "CaptionClose", 9), selected ? Theme.Contrast : Theme.ContrastSoft);

            if (close.OnHover())
            {
                close.Background(Theme.Border, 10);
            }

            if (close.OnClick())
            {
                RequestCloseTab(i);
                return;
            }
        }
    }

    /// <summary>Opens the compiled file of a path named in a resource, if the package has it.</summary>
    private void OpenPath(PackageTree package, string path)
    {
        if (VpkLink.IsVpkLink(path))
        {
            OpenFromDisk(path);
            return;
        }

        // References name source files, shaders name their files as they are
        var compiled = path.EndsWith(".vcs", StringComparison.Ordinal) || path.EndsWith("_c", StringComparison.Ordinal) ? path : path + "_c";

        if (package.Package!.FindEntry(compiled) is { } entry)
        {
            OpenEntry(package, entry);
            return;
        }

        // Look in the other packages and folders of the game, as resources load their dependencies
        using var loader = new GameFileLoader(package.Package, package.Path);
        AppSettings.ApplyGameSearchPaths(loader);
        var (pathOnDisk, foundPackage, foundEntry) = loader.FindFile(compiled, logNotFound: false);

        if (pathOnDisk != null)
        {
            OpenFromDisk(pathOnDisk);
        }
        else if (foundPackage is not null and not NestedPackage && foundEntry != null)
        {
            OpenFromDisk(VpkLink.Create([PackageTree.FilePath(foundPackage), foundEntry.GetFullPath()]));
        }
        else
        {
            Log.Error(nameof(ViewerApp), "File not found: " + compiled);
        }
    }

    private void OpenEntry(PackageTree package, PackageEntry entry, bool withViewer = true)
    {
        var index = withViewer ? Tabs.FindIndex(tab => tab.File?.Entry == entry) : -1;

        if (index < 0)
        {
            Log.Info(nameof(ViewerApp), "Opening " + entry.GetFullPath());
            Func<Resource, IResourceViewer?> createViewer = withViewer
                ? resource => CreateViewer(resource, package.Package, package.Path, file => OpenPath(package, file))
                : static _ => null;
            var file = new FileView(package.Package!, entry, Wake, createViewer)
            {
                OpenReference = path => OpenPath(package, path),
                CreateImageViewer = bitmap => CreateImageViewer(bitmap, null),
                CreateNavViewer = nav => CreateNavViewer(nav, package.Package, package.Path, inTab: true),
            };
            Tabs.Add(new Tab(entry.GetFileName(), entry.TypeName, isExtensionIcon: true) { File = file, Owner = package });
            index = Tabs.Count - 1;
        }

        SelectedTab = index;
    }

    /// <summary>Opens a tab showing text produced on the thread pool.</summary>
    private void ShowText(string title, string icon, Func<string> produce)
    {
        var text = new TextPane(Wake);
        text.Show(produce);
        Tabs.Add(new Tab(title, icon, isExtensionIcon: false) { Text = text });
        SelectedTab = Tabs.Count - 1;
    }

    /// <summary>Viewer of a decoded image file, on the preview's render thread for a package preview.</summary>
    private TextureView CreateImageViewer(SKBitmap bitmap, RenderThread? previewThread)
        => new(previewThread ?? TakeRenderThread(), bitmap, "IMAGE") { SidebarOnLeft = previewThread == null };

    /// <summary>3D view of a navigation mesh or space, on a render thread of its own.</summary>
    private SceneView CreateNavViewer(object nav, Package? vpk, string path, bool inTab)
    {
        SceneView view = nav switch
        {
            NavMeshFile navMesh => new NavMeshView(TakeRenderThread(), vpk, path, navMesh),
            NavSpaceFile navSpace => new NavSpaceView(TakeRenderThread(), vpk, path, navSpace),
            _ => throw new ArgumentException("Not a navigation file.", nameof(nav)),
        };

        view.SidebarOnLeft = inTab;
        return view;
    }

    /// <summary>
    /// Viewer for a resource, or null to show only its blocks. A file opened in a tab gets the sidebar on the left; a
    /// package preview gets a header naming the file. Textures share the preview's render thread, and scenes always run
    /// on one of their own.
    /// </summary>
    /// <param name="vpk">Package the resource was read from, or null for a file on disk.</param>
    /// <param name="path">Path of the package, or of the file on disk, for finding the game's other files.</param>
    /// <param name="openFile">Opens a file a resource names, such as a model of an entity.</param>
    private IResourceViewer? CreateViewer(Resource resource, Package? vpk, string path, Action<string>? openFile, PackageEntry? previewEntry = null, RenderThread? previewThread = null)
    {
        var inTab = previewEntry == null;
        string? headerName = null;
        AtlasImage headerIcon = default;

        if (previewEntry != null)
        {
            headerName = previewEntry.GetFileName();
            headerIcon = Icons.ForExtension(previewEntry.TypeName, (int)Ui!.Px(16));
        }

        var isLut = resource.DataBlock is PostProcessing postProcessing && postProcessing.Data.ContainsKey("m_colorCorrectionVolumeData");

        if (resource.ResourceType == ResourceType.Texture || isLut)
        {
            return new TextureView(previewThread ?? TakeRenderThread(), resource) { SidebarOnLeft = inTab, HeaderName = headerName, HeaderIcon = headerIcon };
        }

        // Vector graphics are rasterized once and shown as an image, which is fast for the icon sized files
        if (resource.ResourceType == ResourceType.PanoramaVectorGraphic && resource.DataBlock is Panorama panorama)
        {
            return new TextureView(previewThread ?? TakeRenderThread(), FileView.RasterizeSvg(panorama.Data), "TEXTURE")
            {
                SvgData = panorama.Data,
                SidebarOnLeft = inTab,
                HeaderName = headerName,
                HeaderIcon = headerIcon,
            };
        }

        if (resource.ResourceType == ResourceType.Sound && resource.DataBlock is Sound { StreamingDataSize: > 0 })
        {
            return new SoundView(resource, Wake);
        }

        if (resource.ResourceType == ResourceType.EntityLump && resource.DataBlock is EntityLump lump)
        {
            var ioGraph = inTab ? new EntityIOGraphView(lump, vpk, path, Wake) { SidebarOnLeft = true, OpenFile = openFile } : null;
            return new EntityListView(lump, resource.FileName) { OpenFile = openFile, CompanionViewer = ioGraph };
        }

        GraphView? graph = resource.ResourceType switch
        {
            ResourceType.AnimationGraph when resource.DataBlock is AnimGraph animGraph => new AnimGraph1View(animGraph.Data, vpk, path, Wake),
            ResourceType.NmGraph when resource.DataBlock is BinaryKV3 nmGraph => new AnimGraph2View(nmGraph.Data, Wake),
            ResourceType.PulseGraphDef when resource.DataBlock is BinaryKV3 pulseGraph => new PulseGraphView(pulseGraph.Data, Wake),
            _ => null,
        };

        if (graph != null)
        {
            graph.SidebarOnLeft = inTab;
            graph.HeaderName = headerName;
            graph.HeaderIcon = headerIcon;
            graph.OpenFile = openFile;
            return graph;
        }

        if (resource.ResourceType == ResourceType.ChoreoSceneFileData && resource.DataBlock is ChoreoSceneFileData choreo)
        {
            return new ChoreoView(resource.FileName, choreo, Wake);
        }

        if (resource.ResourceType == ResourceType.Shader)
        {
            return new ShaderView(resource.FileName!, vpk, Wake);
        }

        SceneView? scene = resource.ResourceType switch
        {
            ResourceType.Model when resource.DataBlock is Model model => new ModelView(TakeRenderThread(), vpk, path, model) { OpenFile = openFile },
            ResourceType.Mesh when resource.DataBlock is Mesh mesh => new MeshView(TakeRenderThread(), vpk, path, mesh),
            ResourceType.Particle when resource.DataBlock is ParticleSystem system => new ParticleView(TakeRenderThread(), vpk, path, system) { OpenFile = openFile },
            ResourceType.ParticleSnapshot when resource.GetBlockByType(BlockType.SNAP) is ParticleSnapshot snapshot && SnapshotParticleSystem.CanPreview(snapshot)
                => new ParticleView(TakeRenderThread(), vpk, path, SnapshotParticleSystem.Create(snapshot), snapshot),
            ResourceType.Material when resource.DataBlock is Material { ShaderName: "sky.vfx" } => new SkyboxView(TakeRenderThread(), vpk, path, resource),
            ResourceType.Material => new MaterialView(TakeRenderThread(), vpk, path, resource) { OpenFile = openFile },
            ResourceType.PhysicsCollisionMesh when resource.DataBlock is PhysAggregateData physics => new PhysicsView(TakeRenderThread(), vpk, path, physics, resource.FileName!),
            ResourceType.WorldNode when resource.DataBlock is WorldNode node => new WorldNodeView(TakeRenderThread(), vpk, path, node, resource.ExternalReferences),
            ResourceType.NmClip or ResourceType.NmSkeleton => new AnimationView(TakeRenderThread(), vpk, path, resource),
            ResourceType.WorldVisibility when VoxelVisibility.GetWorldVisibility(resource) is { } visibility => new VisibilityView(TakeRenderThread(), vpk, path, visibility),
            ResourceType.VData when resource.DataBlock is BombDamage bombDamage => new BombDamageView(TakeRenderThread(), vpk, path, bombDamage),
            ResourceType.SmartProp when resource.DataBlock is SmartProp smartProp => new SmartPropView(TakeRenderThread(), vpk, path, smartProp),
            ResourceType.World or ResourceType.Map => new WorldView(TakeRenderThread(), vpk, path, resource) { OpenFile = openFile },
            _ => null,
        };

        if (scene == null)
        {
            return null;
        }

        scene.SidebarOnLeft = inTab;
        scene.HeaderName = headerName;
        scene.HeaderIcon = headerIcon;
        return scene;
    }

    private void CloseTab(int index)
    {
        if (RenderView.FullscreenView != null)
        {
            RenderView.FullscreenView = null;
            Ui!.Window.SetFullscreen(false);
        }

        Tabs[index].File?.Dispose();
        Tabs[index].View?.Dispose();

        if (Tabs[index].Package is { Package: { } package } tree)
        {
            ClosedPackages.RemoveAll(static closed => !closed.Package.TryGetTarget(out _));
            ClosedPackages.Add((tree.Path, new WeakReference<Package>(package)));
        }

        Tabs.RemoveAt(index);

        if (SelectedTab >= index)
        {
            SelectedTab = Math.Max(0, SelectedTab - 1);
        }
    }

    /// <summary>Closes a tab, asking first to save the changes of an edited package; busy packages are left open.</summary>
    private void RequestCloseTab(int index)
    {
        var tab = Tabs[index];

        if (tab.Package is { } package && (package.IsSaving || tab.View?.IsBusy == true))
        {
            return;
        }

        if (tab.Package is not { HasUnsavedChanges: true } edited)
        {
            CloseTab(index);
            return;
        }

        SelectedTab = index;

        AskToSave(edited, answer =>
        {
            if (answer == DialogAnswer.No)
            {
                CloseTabIfOpen(tab);
            }
            else if (answer == DialogAnswer.Yes)
            {
                SavePackage(edited, saveAs: false, closeAfter: true);
            }
        });
    }

    private void CloseTabIfOpen(Tab tab)
    {
        var index = Tabs.IndexOf(tab);

        if (index >= 0)
        {
            CloseTab(index);
        }
    }

    private static void AskToSave(PackageTree package, Action<DialogAnswer> answered)
    {
        var name = package.FileOnDisk != null ? Path.GetFileName(package.Path) : "the new VPK";
        MessageDialog.AskYesNoCancel($"Save changes to {name}?", "Unsaved changes", answered);
    }

    /// <summary>
    /// Lets the window close when no package has unsaved changes. Otherwise asks about each one in turn and closes the
    /// window once all are answered, or once the saves they started are done.
    /// </summary>
    public override bool CanClose()
    {
        if (CloseConfirmed)
        {
            return true;
        }

        if (AskingToClose)
        {
            return false;
        }

        var unsaved = new Queue<Tab>();

        for (var i = Tabs.Count - 1; i > 0; i--)
        {
            if (Tabs[i].Package is { IsSaving: false, HasUnsavedChanges: true })
            {
                unsaved.Enqueue(Tabs[i]);
            }
        }

        if (unsaved.Count == 0)
        {
            CloseWhenSaved = Tabs.Exists(static tab => tab.Package is { IsSaving: true });
            return !CloseWhenSaved;
        }

        AskingToClose = true;
        AskToSaveBeforeClose(unsaved, []);
        return false;
    }

    private void AskToSaveBeforeClose(Queue<Tab> unsaved, List<PackageTree> discarded)
    {
        while (unsaved.TryDequeue(out var tab))
        {
            var index = Tabs.IndexOf(tab);

            if (index < 0 || tab.Package is not { IsSaving: false, HasUnsavedChanges: true } package)
            {
                continue;
            }

            SelectedTab = index;
            AskToSave(package, answer =>
            {
                switch (answer)
                {
                    case DialogAnswer.Cancel:
                        CancelClosing();
                        break;
                    case DialogAnswer.No:
                        discarded.Add(package);
                        AskToSaveBeforeClose(unsaved, discarded);
                        break;
                    case DialogAnswer.Yes:
                        SavePackage(package, saveAs: false, closeAfter: true, started =>
                        {
                            if (started)
                            {
                                AskToSaveBeforeClose(unsaved, discarded);
                            }
                            else
                            {
                                CancelClosing();
                            }
                        });
                        break;
                }
            });
            return;
        }

        // Saves still running ask again when they close the window, which must not ask about these
        foreach (var package in discarded)
        {
            package.HasUnsavedChanges = false;
        }

        AskingToClose = false;
        CloseWhenSaved = Tabs.Exists(static tab => tab.Package is { IsSaving: true });

        if (!CloseWhenSaved)
        {
            CloseConfirmed = true;
            Ui!.Window.Close();
        }
    }

    private void CancelClosing()
    {
        AskingToClose = false;
        CloseWhenSaved = false;
    }

    /// <summary>Opens a package for editing in its own tab at <paramref name="index"/>, closing the other tabs of that file.</summary>
    private void OpenPackageEditor(string path, int index)
    {
        path = Path.GetFullPath(path);

        if (PackageFileNames.TryGetArchiveChunkDirectoryFile(path, out var directoryFile))
        {
            path = directoryFile;
        }

        var openIndex = Tabs.FindIndex(tab => tab.Package is { IsEditing: true } package && string.Equals(package.Path, path, StringComparison.OrdinalIgnoreCase));

        if (openIndex >= 0)
        {
            SelectedTab = openIndex;
            return;
        }

        if (Tabs.Exists(static tab => tab.Package is { IsSaving: true }))
        {
            MessageDialog.Warning("A VPK is being saved, open it again once that is done.", "Failed to open VPK");
            return;
        }

        index = CloseTabsUsing(path, null, index);
        index = Math.Clamp(index, 1, Tabs.Count);
        Tabs.Insert(index, new Tab(string.Empty, "vpk", isExtensionIcon: true) { Package = PackageTree.Load(path, Wake, editing: true) });
        SelectedTab = index;
    }

    /// <summary>Opens a new package for editing, with the files of <paramref name="inputFolder"/> added to its root.</summary>
    private void CreatePackageEditor(string? inputFolder)
    {
        var fileName = "new.vpk";

        if (inputFolder != null)
        {
            var folderName = Path.GetFileName(Path.TrimEndingDirectorySeparator(inputFolder));

            if (folderName.Length > 0)
            {
                fileName = folderName + ".vpk";
            }
        }

        var package = PackageTree.CreateNew(fileName);
        package.PendingFolder = inputFolder;
        Tabs.Insert(SelectedTab + 1, new Tab(string.Empty, "vpk", isExtensionIcon: true) { Package = package, CheckedSignature = true });
        SelectedTab++;
    }

    /// <summary>
    /// Closes the tabs of the package file at <paramref name="path"/> and of files opened from it or from
    /// <paramref name="package"/>, without asking to save changes.
    /// </summary>
    /// <returns><paramref name="index"/>, moved left for each closed tab before it.</returns>
    private int CloseTabsUsing(string path, PackageTree? package, int index)
    {
        for (var i = Tabs.Count - 1; i > 0; i--)
        {
            var tab = Tabs[i];
            var tabPackage = tab.Package ?? tab.Owner;

            if (tabPackage == null || (tabPackage == package && tab.Package != null))
            {
                continue;
            }

            if (tabPackage != package && !string.Equals(tabPackage.Path, path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (i < index)
            {
                index--;
            }

            CloseTab(i);
        }

        return index;
    }

    /// <summary>
    /// Writes an edited package on a worker thread, asking for a file first for Save as and for a new package, then opens
    /// the saved file for editing again, or closes the tab when <paramref name="closeAfter"/> is set.
    /// <paramref name="started"/> learns whether writing started, false when cancelled or refused.
    /// </summary>
    private void SavePackage(PackageTree tree, bool saveAs, bool closeAfter, Action<bool>? started = null)
    {
        var tab = Tabs.Find(tab => tab.Package == tree)!;

        if (tab.View?.IsBusy == true)
        {
            MessageDialog.Warning("Files are still being added to this VPK, save it once that is done.", "Failed to save VPK");
            started?.Invoke(false);
            return;
        }

        var package = tree.Package!;

        if (!saveAs && tree.FileOnDisk is { } file)
        {
            ConfirmRepack(tab, file, package.HasChunkFiles, closeAfter, started);
            return;
        }

        FileDialog.SavePackage(Ui!.Window.Handle, Path.GetFileName(tree.Path), package.HasChunkFiles, (path, splitIntoChunks) =>
        {
            var target = Path.GetFullPath(path);
            var error = PackageFileNames.GetPackageFileNameError(target, splitIntoChunks);

            if (package.HasChunkFiles && !splitIntoChunks)
            {
                error = "A VPK with chunk files can only be saved split into chunk files.";
            }

            if (error != null)
            {
                MessageDialog.Warning(error, "Failed to save VPK");
                started?.Invoke(false);
                return;
            }

            ConfirmRepack(tab, target, splitIntoChunks, closeAfter, started);
        }, () => started?.Invoke(false));
    }

    /// <summary>Asks before saving to a file that needs every chunk file copied, then writes the package.</summary>
    private void ConfirmRepack(Tab tab, string target, bool splitIntoChunks, bool closeAfter, Action<bool>? started)
    {
        var package = tab.Package!.Package!;

        if (!package.RequiresRepack(target))
        {
            WritePackage(tab, target, splitIntoChunks && !package.HasChunkFiles, closeAfter, started);
            return;
        }

        MessageDialog.Confirm("Saving to another file copies all chunk files of this VPK.", "Save VPK",
            () => WritePackage(tab, target, repack: true, closeAfter, started),
            () => started?.Invoke(false));
    }

    private void WritePackage(Tab tab, string target, bool repack, bool closeAfter, Action<bool>? started)
    {
        var tree = tab.Package!;
        var package = tree.Package!;

        // Automation and other windows can close the tab or save it while a dialog is open
        if (!Tabs.Contains(tab) || tree.IsSaving)
        {
            started?.Invoke(false);
            return;
        }

        foreach (var other in Tabs)
        {
            if (other.Package is { HasUnsavedChanges: true } otherPackage && otherPackage != tree && string.Equals(otherPackage.FileOnDisk, target, StringComparison.OrdinalIgnoreCase))
            {
                MessageDialog.Warning($"\"{Path.GetFileName(target)}\" has unsaved changes in another tab, save or close it first.", "Failed to save VPK");
                started?.Invoke(false);
                return;
            }
        }

        CloseTabsUsing(target, tree, 0);
        var released = TakeClosedPackages(target);

        // The view reads the package, which must not happen while it is written
        tab.View?.Dispose();
        tab.View = null;
        tree.IsSaving = true;
        Log.Info(nameof(ViewerApp), $"Packing to \"{target}\"...");

        var thread = new Thread(() =>
        {
            Exception? writeError = null;

            try
            {
                // Writing replaces the file, which fails while other packages have it open
                foreach (var closed in released)
                {
                    closed.Dispose();
                }

                package.Write(target, repack);
            }
            catch (Exception e)
            {
                writeError = e;
            }

            PendingActions.Enqueue(() => FinishSave(tab, target, closeAfter, writeError));
            Wake();
        })
        {
            IsBackground = true,
            Name = "PackageSave",
        };
        thread.Start();
        started?.Invoke(true);
    }

    /// <summary>Removes the packages of closed tabs that read <paramref name="path"/> from the list and returns them.</summary>
    private List<Package> TakeClosedPackages(string path)
    {
        var packages = new List<Package>();

        for (var i = ClosedPackages.Count - 1; i >= 0; i--)
        {
            var (closedPath, reference) = ClosedPackages[i];

            if (!string.Equals(closedPath, path, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ClosedPackages.RemoveAt(i);

            if (reference.TryGetTarget(out var package))
            {
                packages.Add(package);
            }
        }

        return packages;
    }

    private void FinishSave(Tab tab, string target, bool closeAfter, Exception? error)
    {
        var tree = tab.Package!;
        tree.IsSaving = false;
        var index = Tabs.IndexOf(tab);

        if (error != null)
        {
            CloseWhenSaved = false;
            SelectedTab = index;

            var message = error.Message;

            if (error is IOException or UnauthorizedAccessException)
            {
                message += "\n\nIt may be used by another program.";
            }

            MessageDialog.Error(message, "Failed to save VPK");
            return;
        }

        tree.Package!.Dispose();
        Log.Info(nameof(ViewerApp), "Saved " + target);

        if (closeAfter)
        {
            CloseTab(index);

            if (CloseWhenSaved && !Tabs.Exists(static other => other.Package is { IsSaving: true }))
            {
                Ui!.Window.Close();
            }

            return;
        }

        Tabs[index] = new Tab(string.Empty, "vpk", isExtensionIcon: true) { Package = PackageTree.Load(target, Wake, editing: true) };
    }

    private void BuildTabContent(Ui ui, Tab tab)
    {
        if (tab.File != null)
        {
            tab.File.Build(ui);
            return;
        }

        if (tab.Explorer != null)
        {
            tab.Explorer.Build(ui);
            return;
        }

        if (tab.Settings != null)
        {
            tab.Settings.Build(ui);
            return;
        }

        if (tab.IsWelcome)
        {
            WelcomeView.Build(ui);
            return;
        }

        if (tab.Text != null)
        {
            tab.Text.Build(ui);
            return;
        }

        if (tab.Package == null)
        {
            BuildConsole(ui);
            return;
        }

        var package = tab.Package;

        if (!package.Done)
        {
            LoadingText.Build(ui, package.StartedAt, package.LoadingLabel, "vpk");
            return;
        }

        if (package.Error != null)
        {
            ui.CurrentNode.AlignContent(0.5f);
            ui.Text(package.Error).TextColor(Theme.ContrastSoft);
            return;
        }

        if (package.IsSaving)
        {
            LoadingText.Build(ui, package.StartedAt, "Saving " + Path.GetFileName(package.Path));
            return;
        }

        if (tab.View == null && package.IsEditing && !tab.CheckedSignature)
        {
            if (package.Package!.IsSigned)
            {
                AskToEditSigned(tab);
                return;
            }

            tab.CheckedSignature = true;
        }

        tab.View ??= CreatePackageView(package);
        tab.View.Build(ui);
    }

    /// <summary>Asks once whether to edit a signed package, closing its tab on Cancel.</summary>
    private void AskToEditSigned(Tab tab)
    {
        if (tab.AskedSignature)
        {
            return;
        }

        tab.AskedSignature = true;
        MessageDialog.Confirm(
            "This VPK is signed. Saving it writes it without the signature, so games that check signatures will not load it.", "Signed VPK",
            () => tab.CheckedSignature = true,
            () => CloseTabIfOpen(tab));
    }

    // Kept out of BuildTabContent so the lambda's closure is not allocated on every frame
    private PackageView CreatePackageView(PackageTree package)
    {
        var view = new PackageView(package, Icons, SmallFont)
        {
            GridMode = StartInGrid || AppSettings.PackageGridView,
            OpenEntry = entry => OpenEntry(package, entry),
            ExportEntry = (entry, decompile) => ExportEntry(package, entry, decompile),
            ExportFolder = (folder, decompile) => ExportFolder(package, folder, decompile),
            ExportEntries = (entries, name, decompile) => ExportEntries(package, entries, name, decompile),
            OpenEntryWithoutViewer = entry => OpenEntry(package, entry, withViewer: false),
            OpenEntryWithDefaultApp = entry => OpenWithDefaultApp(package, entry),
            ShowAssetInfo = entry => ShowText(entry.GetFileName() + " info", "Info", () => AssetInfo.Describe(package.Path, entry)),
            VerifyPackage = () => ShowText(Path.GetFileName(package.Path) + " verify", "VPKMetadata", () => AssetInfo.VerifyPackage(package.Package!)),
            BookmarkEntry = entry =>
            {
                AppSettings.AddBookmark(VpkLink.Create([package.Path, entry.GetFullPath()]));
                RefreshExplorers();
            },
            ShowPackageMetadata = () => ShowText(Path.GetFileName(package.Path) + " metadata", "VPKMetadata", () => AssetInfo.DescribePackage(package.Package!, package.Path)),
            EditPackage = () => OpenPackageEditor(package.Path, Tabs.FindIndex(tab => tab.Package == package)),
            SavePackage = saveAs => SavePackage(package, saveAs, closeAfter: false),
            Wake = Wake,
            StartRenderThread = TakeRenderThread,
            CreatePreview = (entry, thread) => new FileView(package.Package!, entry, Wake, resource => CreateViewer(resource, package.Package, package.Path, file => OpenPath(package, file), entry, thread), isPreview: true)
            {
                CreateImageViewer = bitmap => CreateImageViewer(bitmap, thread),
                CreateNavViewer = nav => CreateNavViewer(nav, package.Package, package.Path, inTab: false),
            },
        };

        if (package.PendingFolder is { } pendingFolder)
        {
            package.PendingFolder = null;
            view.AddFilesFromFolder(pendingFolder);
        }

        if (StartFolder != null)
        {
            view.OpenFolder(StartFolder);
        }

        if (StartFind != null)
        {
            view.Find(StartFind);
        }

        if ((package.StartEntry ?? StartFile) is { } startPath && package.Package!.FindEntry(startPath) is { } startEntry)
        {
            OpenEntry(package, startEntry);
        }

        return view;
    }

    private void BuildConsole(Ui ui)
    {
        const float RowHeight = 17;
        const float Padding = 10;
        const int HeaderRows = 3;

        ReportPackageLoads();

        var scroll = ui.Node().Expand().FlowDir(Axis.Y).PaddingY(Padding).ScrollY();
        var rowCount = HeaderRows + ConsoleLines.Count;

        // Follow new lines while at the end: scrolling up stops it, scrolling back down resumes it. The end is
        // the last layout's, so lines added since then do not count as scrolling up
        if (scroll.IsScrolledToEnd)
        {
            scroll.ScrollToEnd();
        }

        using var scope = scroll.Enter();
        ui.SetFont(CodeView.Font);

        var (first, last) = ui.VisibleRows(scroll, rowCount, RowHeight);
        ui.Node(1, first * RowHeight);

        for (var i = first; i < last; i++)
        {
            using var row = ui.Node().ExpandWidth().Height(RowHeight).PaddingX(Padding).AlignContentY(0.5f).Enter();

            if (i < HeaderRows)
            {
                BuildConsoleHeader(ui, i);
                continue;
            }

            var line = ConsoleLines[i - HeaderRows];

            if (line.Prefix.Length > 0)
            {
                ui.Text(line.Prefix).TextColor(ConsoleTimeColor);
            }

            var text = ui.Text(line.Text).TextColor(ConsoleColor(line.Category));

            if (line.Category == Log.Category.Error)
            {
                text.Background(Rgba.Hex(0x8B0000));
            }
        }

        ui.Node(1, (rowCount - last) * RowHeight);
    }

    private static uint ConsoleTimeColor => Theme.IsLight ? Rgba.Hex(0x808080) : Rgba.Hex(0xA9A9A9);
    private static readonly string ConsoleWelcome = "- Welcome to Source 2 Viewer " + AboutView.ShortVersion;

    private static uint ConsoleColor(Log.Category category) => category switch
    {
        Log.Category.Debug => Theme.IsLight ? Rgba.Hex(0x228B22) : Rgba.Hex(0x90EE90),
        // Errors sit on a dark red background in both themes
        Log.Category.Warn => Theme.IsLight ? Rgba.Hex(0xC05800) : Rgba.Hex(0xFFA500),
        Log.Category.Error => Rgba.Hex(0xFFA500),
        _ => Theme.Contrast,
    };

    private static void BuildConsoleHeader(Ui ui, int row)
    {
        switch (row)
        {
            case 0:
                ui.Text(ConsoleWelcome).TextColor(ConsoleColor(Log.Category.Debug));
                break;
            case 1:
                ui.Text("- If you are experiencing an issue, try updating to the latest dev build from the About window").TextColor(Theme.Contrast);
                break;
        }
    }

    private void ReportPackageLoads()
    {
        if (ReportedLoad || !IsReady)
        {
            return;
        }

        ReportedLoad = true;

        foreach (var tab in Tabs)
        {
            if (tab.Package is { Error: null } package)
            {
                Log.Info(nameof(ViewerApp), string.Create(CultureInfo.InvariantCulture, $"Opened {package.Path}: {package.EntryCount} entries in {package.LoadMilliseconds:0} ms"));
            }
        }
    }

    private static (string Keys, string Action)[] KeyHintsFor(Tab tab) => tab.File?.Viewer switch
    {
        TextureView => TextureKeyHints,
        WorldView => WorldKeyHints,
        MaterialView => MaterialKeyHints,
        SceneView => SceneKeyHints,
        GraphView => GraphKeyHints,
        SoundView => SoundKeyHints,
        _ => KeyHints,
    };

    /// <summary>The window title of a tab: the path of its file or package, or its title.</summary>
    private string StatusText(Tab tab)
    {
        if (tab != StatusTab)
        {
            StatusTab = tab;
            StatusLine = tab.IsConsole ? "Source 2 Viewer" : $"Source 2 Viewer - {tab.Package?.Path ?? tab.File?.Path ?? tab.Title}";
        }

        return StatusLine;
    }

    private void BuildStatusBar(Ui ui)
    {
        const float BarPadding = 12;
        const float Gap = 6;
        const string UpdateText = "Update available";

        var barNode = ui.Node().ExpandWidth().Height(30).PaddingX(BarPadding).Gap(Gap).AlignContentY(0.5f);
        using var bar = barNode.Enter();
        var title = StatusText(Tabs[SelectedTab]);
        var hints = KeyHintsFor(Tabs[SelectedTab]);
        ui.Text(title).ExpandWidth();

        // The title keeps its width, and hints that would crowd it drop off from the right
        var room = (barNode.Rect.Width - Font.Measure(title) - Font.Measure(AboutView.ShortVersion)) / ui.Scale;
        room -= (2 * BarPadding) + 10 + (2 * Gap);

        if (UpdateCheck.IsUpdateAvailable)
        {
            room -= (Font.Measure(UpdateText) / ui.Scale) + 20 + Gap;
        }

        foreach (var (keys, action) in hints)
        {
            room -= ((Font.Measure(keys) + Font.Measure(action)) / ui.Scale) + 12 + (2 * Gap);

            if (room < 0)
            {
                break;
            }

            ui.Text(keys).Padding(5, 1).Border(Theme.KeycapBorder, 1, 3).Background(Theme.Border, 3);
            ui.Text(action).MarginLeft(2).TextColor(Theme.ContrastSoft);
        }

        if (UpdateCheck.IsUpdateAvailable)
        {
            var update = ui.Text(UpdateText).MarginLeft(10).Padding(5, 1).TextColor(Theme.Contrast).Background(Theme.Accent, 3);

            if (update.OnClick())
            {
                ShowAbout();
            }
        }

        ui.Text(AboutView.ShortVersion).MarginLeft(10).TextColor(Theme.ContrastSoft);
    }
}
