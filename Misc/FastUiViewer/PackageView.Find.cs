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

    private FolderItem[] ContentItems => SearchResults ?? SelectedFolder.Items;

    /// <summary>Opens the find bar with its text field focused.</summary>
    public void ShowFind()
    {
        FindOpen = true;
        FocusFind = true;
        ClosePreview();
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
        SelectedItem = -1;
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
            SelectedItem = -1;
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

    private void StartSearch()
    {
        var query = new PackageSearchQuery(FindText, (PackageSearchType)FindType, MatchCase, WholeWord, UseRegex, AllWords);
        FindError = PackageSearch.GetError(query);

        if (FindError != null)
        {
            return;
        }

        var folder = OnlyInFolder && SelectedFolder.Parent != null ? SelectedFolder : null;
        var candidates = new List<PackageEntry>();
        CollectFiles(folder ?? Tree.Root, candidates);

        ClosePreview();
        SearchCancel?.Dispose();
        SearchCancel = new CancellationTokenSource();
        SearchProgress = 0;
        SearchTotal = candidates.Count;
        Searching = true;

        var token = SearchCancel.Token;
        var package = Tree.Package!;
        var progress = new Progress(this);
        var thread = new Thread(() => RunSearch(package, candidates, query, folder, progress, token))
        {
            IsBackground = true,
            Name = "PackageSearch",
        };
        thread.Start();
    }

    private void RunSearch(Package package, List<PackageEntry> candidates, PackageSearchQuery query, PackageFolder? folder, Progress progress, CancellationToken token)
    {
        var (matches, notSearched) = PackageSearch.Find(package, candidates, query, progress, token);
        matches.Sort(static (a, b) => string.Compare(a.GetFullPath(), b.GetFullPath(), StringComparison.OrdinalIgnoreCase));

        var items = new FolderItem[matches.Count];

        for (var i = 0; i < matches.Count; i++)
        {
            var entry = matches[i];
            items[i] = new FolderItem(entry.GetFullPath(), PackageFolder.FormatSize(entry.TotalLength), entry.TypeName, null, entry);
        }

        var summary = new StringBuilder();
        summary.Append(SearchTypeNames[(int)query.Type]).Append(" \"").Append(query.Text).Append('"');

        if (folder != null)
        {
            summary.Append(" in ").Append(folder.FullPath);
        }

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
