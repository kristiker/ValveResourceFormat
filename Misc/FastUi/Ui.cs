using System.Runtime.InteropServices;
using Sandbox.Layout;

namespace FastUi;

/// <summary>Input gathered between two frames, in framebuffer pixels.</summary>
internal sealed class InputState
{
    public float MouseX = -1;
    public float MouseY = -1;
    public bool MouseDown;
    public bool MousePressed;
    public bool MouseReleased;
    public bool DoubleClick;
    public float WheelY;
    public readonly List<UiKey> Keys = [];

    public void EndFrame()
    {
        MousePressed = false;
        MouseReleased = false;
        DoubleClick = false;
        WheelY = 0;
        Keys.Clear();
    }
}

internal enum UiKey
{
    Up,
    Down,
    PageUp,
    PageDown,
    Home,
    End,
    Enter,
    Backspace,
    Back,
    Forward,
}

[Flags]
internal enum BoxFlags
{
    None = 0,
    Clickable = 1 << 0,
    Clip = 1 << 1,
    Scroll = 1 << 2,
}

/// <summary>
/// A UI element. Rebuilt every frame by key; the layout node, rect and animation state survive while it keeps being built.
/// </summary>
internal sealed class Box
{
    public ulong Key { get; }
    public LayoutNode Node { get; } = new();
    public LayoutStyle Style => Node.Style;
    public uint LastFrame;
    public readonly List<Box> Children = [];

    public BoxFlags Flags;
    public uint Background;
    public uint HoverBackground;
    public uint BorderColor;
    public float BorderWidth;
    public float Radius;
    public uint ShadowColor;
    public float ShadowSoftness;
    public uint TextColor;
    public Font? Font;
    public Action<Box, DrawList>? CustomDraw;

    /// <summary>Absolute rect in framebuffer pixels from the last layout.</summary>
    public RectI Rect;

    /// <summary>0 to 1, eased toward 1 while hovered.</summary>
    public float Hover;

    public float ScrollY;
    public float ScrollTarget;
    public float ContentHeight;

    private string? text;

    public Box(ulong key)
    {
        Key = key;
        Node.Context = this;
    }

    public string? Text
    {
        get => text;
        set
        {
            if (ReferenceEquals(text, value) || text == value)
            {
                return;
            }

            text = value;
            Node.MeasureFunc = value is null ? null : MeasureTextFunc;
            Node.MarkDirty();
        }
    }

    private static readonly MeasureFunc MeasureTextFunc = MeasureText;

    private static LayoutSize MeasureText(LayoutNode node, float width, MeasureMode widthMode, float height, MeasureMode heightMode)
    {
        var box = (Box)node.Context;
        var font = box.Font!;
        var measured = font.Measure(box.text);

        if (widthMode != MeasureMode.Undefined)
        {
            measured = Math.Min(measured, width);
        }

        return new LayoutSize(measured, font.LineHeight);
    }

    public void ResetVisuals()
    {
        Flags = BoxFlags.None;
        Background = 0;
        HoverBackground = 0;
        BorderColor = 0;
        BorderWidth = 0;
        Radius = 0;
        ShadowColor = 0;
        ShadowSoftness = 0;
        TextColor = 0;
        CustomDraw = null;
        Children.Clear();
    }
}

/// <summary>Result of <see cref="Ui.Interact"/> for one box this frame.</summary>
internal readonly record struct Interaction(bool Hovered, bool Pressed, bool Clicked, bool DoubleClicked);

/// <summary>
/// Immediate mode UI over a retained flexbox tree: build calls set styles every frame, and the
/// layout tree only relayouts what changed because unchanged style writes are ignored.
/// </summary>
internal sealed class Ui
{
    private const float HoverSpeed = 18f;
    private const float ScrollSpeed = 22f;

    private readonly Dictionary<ulong, Box> Boxes = [];
    private readonly Stack<Box> ParentStack = new();
    private readonly List<Box> BuiltThisFrame = [];
    private readonly List<ulong> Pruned = [];
    private uint Frame;
    private ulong HotKey;
    private ulong ActiveKey;
    private ulong ScrollKey;

    public InputState Input { get; } = new();
    public float Scale { get; set; } = 1f;
    public float DeltaTime { get; private set; }
    public bool WantsAnotherFrame { get; private set; }
    public bool WantsHandCursor => HotKey != 0;
    public Box Root { get; private set; } = null!;

    public float Px(float logical) => MathF.Round(logical * Scale);

    public void BeginFrame(int width, int height, float deltaTime)
    {
        Frame++;
        DeltaTime = Math.Min(deltaTime, 0.1f);
        WantsAnotherFrame = false;
        BuiltThisFrame.Clear();
        ParentStack.Clear();

        Root = GetOrCreate(0x9E3779B97F4A7C15);
        Root.ResetVisuals();
        Root.LastFrame = Frame;
        Root.Style.Width = width;
        Root.Style.Height = height;
        BuiltThisFrame.Add(Root);
        ParentStack.Push(Root);
    }

    public Box Current => ParentStack.Peek();

    /// <summary>Builds a box under the current parent and makes it the parent of following boxes until <see cref="End"/>.</summary>
    public Box Begin(string id, int index = 0)
    {
        var box = Leaf(id, index);
        ParentStack.Push(box);
        return box;
    }

    public void End() => ParentStack.Pop();

    /// <summary>Builds a box under the current parent.</summary>
    public Box Leaf(string id, int index = 0)
    {
        var parent = ParentStack.Peek();
        var key = HashKey(parent.Key, id, index);
        var box = GetOrCreate(key);

        if (box.LastFrame == Frame)
        {
            throw new InvalidOperationException($"Box '{id}' ({index}) was built twice in one frame.");
        }

        box.ResetVisuals();
        box.LastFrame = Frame;
        parent.Children.Add(box);
        BuiltThisFrame.Add(box);
        return box;
    }

    public Box Label(string id, string text, Font font, uint color)
    {
        var box = Leaf(id);
        box.Font = font;
        box.Text = text;
        box.TextColor = color;
        box.Style.FlexShrink = 1;
        box.Style.MinWidth = 0;
        return box;
    }

    /// <summary>Hit testing uses the rect from the previous frame, so input lags layout by one frame.</summary>
    public Interaction Interact(Box box)
    {
        box.Flags |= BoxFlags.Clickable;

        var hovered = HotKey == box.Key;
        var pressed = hovered && Input.MousePressed;

        if (pressed)
        {
            ActiveKey = box.Key;
        }

        var clicked = hovered && Input.MouseReleased && ActiveKey == box.Key;
        return new Interaction(hovered, pressed, clicked, hovered && Input.DoubleClick);
    }

    private Box GetOrCreate(ulong key)
    {
        ref var box = ref CollectionsMarshal.GetValueRefOrAddDefault(Boxes, key, out var exists);

        if (!exists)
        {
            box = new Box(key);
        }

        return box!;
    }

    public void EndFrame(DrawList drawList)
    {
        SyncTree();
        Root.Node.CalculateLayout(Root.Style.Width.Value, Root.Style.Height.Value);
        PlaceRects(Root, 0, 0);
        UpdateHot();
        Animate();
        Draw(Root, drawList);

        if (Input.MouseReleased)
        {
            ActiveKey = 0;
        }

        Input.EndFrame();
    }

    /// <summary>Makes each layout node's children match this frame's build order and drops boxes that were not built.</summary>
    private void SyncTree()
    {
        foreach (var box in BuiltThisFrame)
        {
            var node = box.Node;
            var matches = node.ChildCount == box.Children.Count;

            for (var i = 0; matches && i < box.Children.Count; i++)
            {
                matches = ReferenceEquals(node.GetChild(i), box.Children[i].Node);
            }

            if (matches)
            {
                continue;
            }

            node.RemoveAllChildren();

            foreach (var child in box.Children)
            {
                child.Node.Owner?.RemoveChild(child.Node);
                node.AddChild(child.Node);
            }
        }

        foreach (var (key, box) in Boxes)
        {
            if (box.LastFrame != Frame)
            {
                box.Node.Owner?.RemoveChild(box.Node);
                Pruned.Add(key);
            }
        }

        foreach (var key in Pruned)
        {
            Boxes.Remove(key);
        }

        Pruned.Clear();
    }

    private static void PlaceRects(Box box, float parentX, float parentY)
    {
        var node = box.Node;
        var x = parentX + node.LayoutLeft;
        var y = parentY + node.LayoutTop;
        box.Rect = new RectI((int)MathF.Round(x), (int)MathF.Round(y), (int)MathF.Round(node.LayoutWidth), (int)MathF.Round(node.LayoutHeight));

        if (box.Children.Count == 0)
        {
            return;
        }

        var childY = y - MathF.Round(box.ScrollY);
        var contentBottom = 0f;

        foreach (var child in box.Children)
        {
            PlaceRects(child, x, childY);
            contentBottom = Math.Max(contentBottom, child.Node.LayoutTop + child.Node.LayoutHeight);
        }

        box.ContentHeight = contentBottom + node.LayoutPadding(PhysicalEdge.Bottom);
    }

    private void UpdateHot()
    {
        var previousHot = HotKey;
        HotKey = 0;
        ScrollKey = 0;
        FindHot(Root, new RectI(0, 0, Root.Rect.Width, Root.Rect.Height));

        // This frame was built against the old hot box, rebuild so hover shows without waiting for the next event
        WantsAnotherFrame |= previousHot != HotKey;
    }

    private void FindHot(Box box, RectI clip)
    {
        if (!clip.Contains(Input.MouseX, Input.MouseY) || !box.Rect.Contains(Input.MouseX, Input.MouseY))
        {
            return;
        }

        if ((box.Flags & BoxFlags.Clickable) != 0)
        {
            HotKey = box.Key;
        }

        if ((box.Flags & BoxFlags.Scroll) != 0)
        {
            ScrollKey = box.Key;
        }

        if ((box.Flags & BoxFlags.Clip) != 0)
        {
            clip = clip.Intersect(box.Rect);
        }

        foreach (var child in box.Children)
        {
            FindHot(child, clip);
        }
    }

    private void Animate()
    {
        if (ScrollKey != 0 && Input.WheelY != 0 && Boxes.TryGetValue(ScrollKey, out var scrolled))
        {
            scrolled.ScrollTarget -= Input.WheelY * Px(60);
        }

        foreach (var box in BuiltThisFrame)
        {
            var hoverTarget = box.Key == HotKey ? 1f : 0f;
            box.Hover = Approach(box.Hover, hoverTarget, HoverSpeed, 0.01f);

            if ((box.Flags & BoxFlags.Scroll) != 0)
            {
                var maxScroll = Math.Max(0, box.ContentHeight - box.Rect.Height);
                box.ScrollTarget = Math.Clamp(box.ScrollTarget, 0, maxScroll);
                box.ScrollY = Approach(box.ScrollY, box.ScrollTarget, ScrollSpeed, 0.25f);
            }
        }
    }

    /// <summary>Exponential ease that snaps within <paramref name="epsilon"/> and requests frames until it settles.</summary>
    public float Approach(float current, float target, float speed, float epsilon)
    {
        if (MathF.Abs(target - current) <= epsilon)
        {
            return target;
        }

        WantsAnotherFrame = true;
        return current + (target - current) * (1f - MathF.Exp(-speed * DeltaTime));
    }

    private static void Draw(Box box, DrawList list)
    {
        var r = box.Rect;

        if (box.ShadowColor != 0)
        {
            list.Shadow(r.X, r.Y + box.ShadowSoftness * 0.5f, r.Width, r.Height, box.ShadowColor, box.ShadowSoftness, box.Radius);
        }

        list.Rect(r.X, r.Y, r.Width, r.Height, box.Background, box.Radius);

        if (box.HoverBackground != 0 && box.Hover > 0)
        {
            list.Rect(r.X, r.Y, r.Width, r.Height, Rgba.WithAlpha(box.HoverBackground, box.Hover), box.Radius);
        }

        if (box.BorderWidth > 0)
        {
            list.Border(r.X, r.Y, r.Width, r.Height, box.BorderColor, box.BorderWidth, box.Radius);
        }

        if (box.Text is { } text && box.Font is { } font)
        {
            var padLeft = box.Node.LayoutPadding(PhysicalEdge.Left);
            var padTop = box.Node.LayoutPadding(PhysicalEdge.Top);
            var padRight = box.Node.LayoutPadding(PhysicalEdge.Right);
            list.Text(font, text, r.X + padLeft, r.Y + padTop, box.TextColor, r.Width - padLeft - padRight);
        }

        box.CustomDraw?.Invoke(box, list);

        if (box.Children.Count == 0)
        {
            return;
        }

        var clip = (box.Flags & BoxFlags.Clip) != 0;
        if (clip)
        {
            list.PushClip(r);
        }

        foreach (var child in box.Children)
        {
            Draw(child, list);
        }

        if (clip)
        {
            list.PopClip();
        }
    }

    /// <summary>FNV-1a over the parent key, id and index.</summary>
    private static ulong HashKey(ulong parent, string id, int index)
    {
        const ulong Prime = 0x100000001B3;
        var hash = (0xCBF29CE484222325 ^ parent) * Prime;

        foreach (var c in id)
        {
            hash = (hash ^ c) * Prime;
        }

        hash = (hash ^ (uint)index) * Prime;
        return hash == 0 ? 1 : hash;
    }
}
