using System.Diagnostics;

namespace FastUi;

/// <summary>
/// Code view whose text is replaced on demand and produced on the thread pool, showing the exception text when
/// producing it fails. A result that arrives after a newer request is dropped.
/// </summary>
internal sealed class TextPane(Action wake)
{
    private readonly Lock Sync = new();
    private CodeView? View;
    private int Version;
    private long StartedAt;

    /// <summary>Showing text, or never asked for any.</summary>
    public bool IsReady
    {
        get
        {
            lock (Sync)
            {
                return View != null || Version == 0;
            }
        }
    }

    /// <summary>Starts producing new text, on the UI thread.</summary>
    public void Show(Func<string> produce)
    {
        int version;

        lock (Sync)
        {
            version = ++Version;
            View = null;
        }

        StartedAt = Stopwatch.GetTimestamp();

        ThreadPool.QueueUserWorkItem(_ =>
        {
            CodeView view;

            try
            {
                view = new CodeView(produce());
            }
            catch (Exception e)
            {
                view = new CodeView(e.ToString());
            }

            lock (Sync)
            {
                if (Version == version)
                {
                    View = view;
                }
            }

            wake();
        });
    }

    public void Build(Ui ui)
    {
        CodeView? view;
        int version;

        lock (Sync)
        {
            view = View;
            version = Version;
        }

        if (view != null)
        {
            view.Build(ui);
        }
        else if (version > 0)
        {
            LoadingText.Build(ui, StartedAt, "Loading\u2026");
        }
    }
}

/// <summary>Draggable divider that sets the width of the pane left of it.</summary>
internal sealed class SplitPane(float width, float minLeft, float minRight)
{
    private float? DragStartWidth;

    /// <summary>Width of the left pane, in logical pixels.</summary>
    public float Width { get; private set; } = width;

    public void BuildSplitter(Ui ui)
    {
        var splitter = ui.Node().Width(5).ExpandHeight().AlignContentX(1).Background(Theme.AppMiddle).Cursor(UiCursor.ResizeHorizontal);
        var active = splitter.OnHover();

        if (splitter.OnDrag(out var delta))
        {
            DragStartWidth ??= Width;
            var maxWidth = MathF.Max(minLeft, (ui.WindowWidth / ui.Scale) - minRight);
            Width = Math.Clamp(DragStartWidth.Value + delta.X, minLeft, maxWidth);
            active = true;
        }
        else
        {
            DragStartWidth = null;
        }

        using var scope = splitter.Enter();
        ui.Node(Size.Pixels(1), Size.Expand()).Background(active ? Theme.Accent : Theme.Border);
    }
}
