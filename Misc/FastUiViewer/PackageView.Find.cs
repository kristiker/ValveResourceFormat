using System.Globalization;
using System.Text;
using ValvePak;
using ValveResourceFormat.IO;

namespace FastUi;

/// <summary>Source 2 Viewer's Find: searches the package by name or contents and lists the matches in place of a folder.</summary>
internal sealed partial class PackageView
{
    private static readonly string[] SearchTypeNames = ["File name", "Full path", "File contents", "File contents hex bytes"];

    /// <summary>A finished search, handed from the search thread to the UI.</summary>
    private sealed record SearchResult(FolderItem[] Items, string Summary);

    private bool FindOpen;
    private bool FocusFind;
    private string FindText = string.Empty;
    private int FindType;
    private bool FindTypeOpen;
    private bool MatchCase;
    private bool WholeWord;
    private bool UseRegex;
    private bool AllWords;
    private bool OnlyInFolder;
    private string? FindError;

    private string[] ExtensionOptions = [AnyExtension];
    private int ExtensionIndex;
    private bool ExtensionOpen;

    // Asset info filter, loaded on a thread the first time the find bar opens
    private volatile AssetInfo.SearchData? FilterData;
    private volatile bool FilterDataLoaded;
    private bool FilterDataRequested;
    private string[] FilterKeyOptions = [AnyAssetInfo];
    private int FilterKeyIndex;
    private bool FilterKeyOpen;
    private string[] FilterValueOptions = [AnyValue];
    private int FilterValueIndex;
    private bool FilterValueOpen;

    private const string AnyExtension = "Any extension";
    private const string AnyAssetInfo = "Any asset info";
    private const string AnyValue = "Any value";

    private volatile SearchResult? PendingResult;
    private CancellationTokenSource? SearchCancel;
    private int SearchProgress;
    private int SearchTotal;
    private bool Searching;

    /// <summary>Matches of the last search, listed instead of the selected folder until closed.</summary>
    private FolderItem[]? SearchResults;
    private string SearchSummary = string.Empty;

    /// <summary>Called on the UI thread when a search on another thread needs a frame.</summary>
    public Action? Wake { get; init; }

    private FolderItem[] ContentItems => Sorted(SearchResults ?? SelectedFolder.Items);

    /// <summary>Opens the find bar with its text field focused.</summary>
    public void ShowFind()
    {
        FindOpen = true;
        FocusFind = true;
        ClosePreview();

        var selected = ExtensionOptions[ExtensionIndex];
        ExtensionOptions = [AnyExtension, .. Tree.Package!.Entries?.Keys.Order(AssetInfo.NumericComparer) ?? Enumerable.Empty<string>()];
        ExtensionIndex = Math.Max(0, Array.IndexOf(ExtensionOptions, selected));

        if (FilterDataRequested)
        {
            return;
        }

        FilterDataRequested = true;
        var path = Tree.Path;
        var thread = new Thread(() =>
        {
            FilterData = AssetInfo.LoadSearchData(path);
            FilterDataLoaded = true;
            Wake?.Invoke();
        })
        {
            IsBackground = true,
            Name = "AssetSearchData",
        };
        thread.Start();
    }

    /// <summary>Opens the find bar and searches file names for <paramref name="text"/>.</summary>
    public void Find(string text)
    {
        ShowFind();
        FindText = text;
        StartSearch();
    }

    private void CloseSearchResults()
    {
        SearchResults = null;
        ClearSelection();
        ResetListScroll = true;
    }

    private void BuildFind(Ui ui)
    {
        if (PendingResult is { } result)
        {
            PendingResult = null;
            Searching = false;
            SearchResults = result.Items;
            SearchSummary = result.Summary;
            ClearSelection();
            ResetListScroll = true;
        }

        if (!FindOpen)
        {
            return;
        }

        using var panel = ui.Node().ExpandWidth().FlowDir(Axis.Y).PaddingX(10).PaddingY(8).Gap(6).Background(Theme.AppMiddle).Enter();
        ui.SetFont(Sidebar.BodyFont);
        var submitted = false;

        using (ui.Node().ExpandWidth().Height(Sidebar.ControlHeight).Gap(6).AlignContentY(0.5f).Enter())
        {
            // Buttons share the row by label length, so the field takes a large weight to fill the rest
            var field = ui.Node().Width(Size.Expand(80)).Height(Sidebar.ControlHeight).PaddingX(8).AlignContentY(0.5f).Clip()
                .Background(Theme.AppSoft, 4).Border(Theme.Border, 1, 4);

            if (FocusFind)
            {
                FocusFind = false;
                ui.Focus(field);
            }

            ui.TextField(field, ref FindText, "Find\u2026", Theme.Contrast, Theme.ContrastSoft, Theme.Accent, out submitted);
            Sidebar.DropdownField(ui, SearchTypeNames, default, ref FindType, ref FindTypeOpen, 200);

            if (Searching)
            {
                if (Sidebar.Button(ui, "Cancel"))
                {
                    SearchCancel?.Cancel();
                }
            }
            else
            {
                submitted |= Sidebar.Button(ui, "Find");
            }

            if (Sidebar.Button(ui, "Close"))
            {
                FindOpen = false;
                SearchCancel?.Cancel();
            }
        }

        using (ui.Node().ExpandWidth().Gap(12).Enter())
        {
            Sidebar.Checkbox(ui, "Match case", ref MatchCase);
            Sidebar.Checkbox(ui, "Whole word", ref WholeWord);
            Sidebar.Checkbox(ui, "Regex", ref UseRegex);
            Sidebar.Checkbox(ui, "All words", ref AllWords);
            Sidebar.Checkbox(ui, "Only in this folder", ref OnlyInFolder);
        }

        BuildFilters(ui);

        if (Searching)
        {
            ui.Text(string.Create(CultureInfo.InvariantCulture, $"Searching {Volatile.Read(ref SearchProgress):N0} of {SearchTotal:N0} files\u2026")).TextColor(Theme.ContrastSoft);
            ui.RequestFrame();
        }
        else if (FindError != null)
        {
            ui.Text(FindError).TextColor(Theme.ContrastSoft);
        }

        if (submitted && !Searching)
        {
            StartSearch();
        }
    }

    private void BuildFilters(Ui ui)
    {
        using var row = ui.Node().ExpandWidth().Gap(6).AlignContentY(0.5f).Enter();
        Sidebar.DropdownField(ui, ExtensionOptions, default, ref ExtensionIndex, ref ExtensionOpen, 200);

        if (!FilterDataLoaded)
        {
            ui.SetFont(Sidebar.SmallFont);
            ui.Text("Loading asset info\u2026").TextColor(Theme.ContrastSoft);
            return;
        }

        if (FilterData is not { } data)
        {
            return;
        }

        if (FilterKeyOptions.Length == 1)
        {
            FilterKeyOptions = [AnyAssetInfo, .. data.Keys];
        }

        if (Sidebar.DropdownField(ui, FilterKeyOptions, default, ref FilterKeyIndex, ref FilterKeyOpen, 220))
        {
            FilterValueIndex = 0;
            FilterValueOptions = FilterKeyIndex == 0 ? [AnyValue] : [AnyValue, .. data.Values[FilterKeyOptions[FilterKeyIndex]]];
        }

        if (FilterKeyIndex > 0)
        {
            Sidebar.DropdownField(ui, FilterValueOptions, default, ref FilterValueIndex, ref FilterValueOpen, 220);
        }
    }

    private void StartSearch()
    {
        var query = new PackageSearchQuery(FindText, (PackageSearchType)FindType, MatchCase, WholeWord, UseRegex, AllWords);
        FindError = PackageSearch.GetError(query);

        if (FindError != null)
        {
            return;
        }

        var folder = OnlyInFolder && SelectedFolder.Parent != null ? SelectedFolder : null;
        var extension = ExtensionIndex > 0 ? ExtensionOptions[ExtensionIndex] : null;
        var filterKey = FilterKeyIndex > 0 && FilterData != null ? FilterKeyOptions[FilterKeyIndex] : null;
        var filterValue = FilterValueIndex > 0 ? FilterValueOptions[FilterValueIndex] : null;

        // An empty search lists all files only when something narrows them down
        if (query.Text.Length == 0 && folder == null && extension == null && filterKey == null)
        {
            return;
        }

        var all = new List<PackageEntry>();
        CollectFiles(folder ?? Tree.Root, all);
        var candidates = new List<PackageEntry>(all.Count);

        foreach (var entry in all)
        {
            if ((extension == null || entry.TypeName == extension) && (filterKey == null || FilterData!.Matches(entry, filterKey, filterValue)))
            {
                candidates.Add(entry);
            }
        }

        var filters = new StringBuilder();

        if (extension != null)
        {
            filters.Append(", ").Append(extension);
        }

        if (filterKey != null)
        {
            filters.Append(", ").Append(filterKey).Append(" = ").Append(filterValue ?? "any");
        }

        var filterText = filters.ToString();

        ClosePreview();
        SearchCancel?.Dispose();
        SearchCancel = new CancellationTokenSource();
        SearchProgress = 0;
        SearchTotal = candidates.Count;
        Searching = true;

        var token = SearchCancel.Token;
        var package = Tree.Package!;
        var progress = new Progress(this);
        var thread = new Thread(() => RunSearch(package, candidates, query, folder, filterText, progress, token))
        {
            IsBackground = true,
            Name = "PackageSearch",
        };
        thread.Start();
    }

    private void RunSearch(Package package, List<PackageEntry> candidates, PackageSearchQuery query, PackageFolder? folder, string filterText, Progress progress, CancellationToken token)
    {
        var (matches, notSearched) = PackageSearch.Find(package, candidates, query, progress, token);
        matches.Sort(static (a, b) => string.Compare(a.GetFullPath(), b.GetFullPath(), StringComparison.OrdinalIgnoreCase));

        var items = new FolderItem[matches.Count];

        for (var i = 0; i < matches.Count; i++)
        {
            var entry = matches[i];
            items[i] = new FolderItem(entry.GetFullPath(), entry.TotalLength, PackageFolder.FormatSize(entry.TotalLength), entry.TypeName, null, entry);
        }

        var summary = new StringBuilder();
        if (query.Text.Length > 0)
        {
            summary.Append(SearchTypeNames[(int)query.Type]).Append(" \"").Append(query.Text).Append('"');
        }
        else
        {
            summary.Append("All files");
        }

        if (folder != null)
        {
            summary.Append(" in ").Append(folder.FullPath);
        }

        summary.Append(filterText);

        summary.Append(CultureInfo.InvariantCulture, $": {matches.Count:N0} found");

        if (notSearched > 0)
        {
            summary.Append(CultureInfo.InvariantCulture, $", {notSearched:N0} not searched");
        }

        if (token.IsCancellationRequested)
        {
            summary.Append(", cancelled");
        }

        PendingResult = new SearchResult(items, summary.ToString());
        Wake?.Invoke();
    }

    private static void CollectFiles(PackageFolder folder, List<PackageEntry> files)
    {
        files.AddRange(folder.Files);

        foreach (var child in folder.Folders)
        {
            CollectFiles(child, files);
        }
    }

    /// <summary>Counts searched files for the progress line without waking the UI for each one.</summary>
    private sealed class Progress(PackageView view) : IProgress<int>
    {
        public void Report(int value) => Volatile.Write(ref view.SearchProgress, value);
    }
}
