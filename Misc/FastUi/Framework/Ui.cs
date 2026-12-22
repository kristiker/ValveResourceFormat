using System.Runtime.CompilerServices;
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

    /// <summary>Whether the left button is held by a touch or pen contact rather than a mouse.</summary>
    public bool Touch;

    public bool RightDown;
    public bool RightPressed;
    public bool RightReleased;
    public bool MiddleDown;
    public bool MiddlePressed;
    public float WheelY;

    /// <summary>Cursor motion since the last frame while it is captured, during which the mouse position holds still.</summary>
    public Vector2 CapturedDelta;

    /// <summary>Two-finger pinch since the last frame as a scale factor, 1 when none.</summary>
    public float GestureZoom = 1;

    /// <summary>Travel of the point between two fingers since the last frame.</summary>
    public Vector2 GesturePan;

    /// <summary>Point between the two fingers of the last gesture.</summary>
    public Vector2 GestureCenter;

    /// <summary>Whether a two-finger gesture is under way, during which the first finger's mouse input is not a drag.</summary>
    public bool GestureActive;

    public bool Ctrl;
    public bool Shift;
    public bool Alt;

    /// <summary>Keys pressed or repeated since the last frame, in order.</summary>
    public readonly List<UiKey> Keys = [];

    /// <summary>Characters typed since the last frame.</summary>
    public readonly List<char> Typed = [];

    /// <summary>Paths of files and folders dropped on the window since the last frame.</summary>
    public readonly List<string> Dropped = [];

    private readonly bool[] Held = new bool[(int)UiKey.Count];

    public bool IsHeld(UiKey key) => Held[(int)key];

    public void SetHeld(UiKey key, bool held) => Held[(int)key] = held;

    /// <summary>Whether <paramref name="key"/> was pressed this frame with exactly Ctrl among the modifiers.</summary>
    public bool CtrlPressed(UiKey key) => Ctrl && !Alt && Keys.Contains(key);

    /// <summary>Removes a pressed key so later handlers do not see it; returns whether it was pressed.</summary>
    public bool Take(UiKey key) => Keys.Remove(key);

    public void EndFrame()
    {
        MousePressed = false;
        MouseReleased = false;
        RightPressed = false;
        RightReleased = false;
        DoubleClick = false;
        MiddlePressed = false;
        WheelY = 0;
        CapturedDelta = Vector2.Zero;
        GestureZoom = 1;
        GesturePan = Vector2.Zero;
        Keys.Clear();
        Typed.Clear();
        Dropped.Clear();
    }

    /// <summary>Releases every held key and button, after the window lost focus and their releases went elsewhere.</summary>
    public void ReleaseAll()
    {
        Array.Clear(Held);
        MouseDown = false;
        RightDown = false;
        MiddleDown = false;
        Ctrl = false;
        Shift = false;
        Alt = false;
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
    Left,
    Right,
    Escape,
    Tab,
    Delete,
    Space,
    Shift,
    Ctrl,
    Alt,
    A,
    C,
    D,
    E,
    F,
    H,
    L,
    O,
    Q,
    R,
    S,
    U,
    V,
    W,
    X,
    Y,
    Z,
    F5,
    F3,
    F4,
    F10,

    /// <summary>The Menu key, between the right Windows and Ctrl keys.</summary>
    ContextMenu,
    F11,
    Zero,
    Plus,
    Minus,
    One,
    Two,
    Three,
    Four,

    /// <summary>Number of keys, not a key.</summary>
    Count,
}

internal enum Axis : byte
{
    X,
    Y,
}

internal enum SizeKind : byte
{
    Fit,
    Pixels,
    Percent,
    Expand,
}

/// <summary>
/// Length of a node along one axis. Plain numbers convert to logical pixels.
/// </summary>
internal readonly record struct Size(SizeKind Kind, float Value)
{
    /// <summary>Size of the content, may shrink below it when space runs out.</summary>
    public static Size Fit => default;

    public static Size Pixels(float value) => new(SizeKind.Pixels, value);

    /// <summary>Percentage of the parent, 0 to 100.</summary>
    public static Size Percent(float value) => new(SizeKind.Percent, value);

    /// <summary>Fills the remaining space, shared between siblings by weight.</summary>
    public static Size Expand(float weight = 1) => new(SizeKind.Expand, weight);

    public static implicit operator Size(float pixels) => Pixels(pixels);
}

/// <summary>Mouse cursor shape a node asks for while hovered or dragged.</summary>
internal enum UiCursor : byte
{
    Default,
    Hand,
    ResizeHorizontal,
    ResizeVertical,
    Text,
}

[Flags]
internal enum BoxFlags : byte
{
    None = 0,
    Hoverable = 1 << 0,
    Clickable = 1 << 1,
    Clip = 1 << 2,
    Scroll = 1 << 3,
    Overlay = 1 << 4,
    Focusable = 1 << 5,
}

/// <summary>What a focused node does with the keyboard, which decides whether views still see key presses.</summary>
internal enum FocusKind : byte
{
    None,

    /// <summary>Takes only Enter and Space, and only after Tab moved focus to it.</summary>
    Control,

    /// <summary>Reads arrows and other keys, like a list or a dropdown.</summary>
    Keys,

    /// <summary>Takes typed text.</summary>
    Text,
}

/// <summary>Layout settings recorded by the <see cref="Node"/> setters and applied to the layout tree at the end of the frame.</summary>
internal struct NodeSpec
{
    public Size Width;
    public Size Height;
    public Axis Flow;
    public float Gap;
    public float PaddingLeft;
    public float PaddingTop;
    public float PaddingRight;
    public float PaddingBottom;
    public float MarginLeft;
    public float MarginTop;
    public float MarginRight;
    public float MarginBottom;

    /// <summary>Content alignment, 0 at the start, 0.5 centered, 1 at the end.</summary>
    public float AlignX;
    public float AlignY;
    public bool SpaceBetween;

    /// <summary>Top left corner of an overlay node, in framebuffer pixels.</summary>
    public Vector2 OverlayPosition;

    /// <summary>Whether the node is placed by <see cref="Inset"/> over its parent instead of in its flow.</summary>
    public bool Absolute;

    /// <summary>Distances from the parent's left, top, right and bottom edges; NaN leaves an edge free.</summary>
    public Vector4 Inset;
}

internal enum DrawKind : byte
{
    Fill,
    Stroke,
    Shadow,
    Text,
    Image,
    Texture,
    Custom,
    MaskCorners,
}

/// <summary>A draw recorded during the build and resolved against the node rect after layout. Lengths are logical pixels.</summary>
internal struct DrawCommand
{
    public DrawKind Kind;
    public bool WholeNode;
    public uint Color;
    public uint Color2;
    public float Radius;
    public float Thickness;
    public float X;
    public float Y;
    public float Width;
    public float Height;
    public string? Text;
    public Font? Font;
    public float AlignX;
    public float AlignY;
    public AtlasImage Image;
    public uint Texture;
    public LiveTexture? LiveTexture;
    public Vector4 Uv;
    public bool Opaque;
    public Action<RectI, DrawList>? Custom;
}

/// <summary>
/// Persistent storage behind a <see cref="Node"/>: the layout node, last rect and scroll state survive while the node keeps being built.
/// </summary>
internal sealed class Box
{
    public ulong Key { get; private set; }
    public LayoutNode Node { get; } = new();
    public LayoutStyle Style => Node.Style;
    public uint LastFrame;
    public readonly List<Box> Children = [];
    public readonly List<DrawCommand> Commands = [];

    /// <summary>How many leading <see cref="Commands"/> are backgrounds, which stay behind everything added later.</summary>
    public int BackgroundCount;

    public NodeSpec Spec;
    public BoxFlags Flags;
    public UiCursor Cursor;
    public string? PendingText;
    public Font? Font;
    public uint TextColor;
    public float TextAlignX;
    public float TextAlignY;

    /// <summary>Absolute rect in framebuffer pixels from the last layout.</summary>
    public RectI Rect;

    public float ScrollY;
    public float ScrollTarget;
    public float ContentHeight;

    /// <summary>Jumps to <see cref="ScrollTarget"/> at the next scroll update instead of easing there.</summary>
    public bool SnapScroll;

    /// <summary>Start and end of the running scroll ease, and seconds into it.</summary>
    public float ScrollFrom;
    public float ScrollTo;
    public float ScrollElapsed;

    /// <summary>Scrollbar hover emphasis from 0 to 1, eased.</summary>
    public float ScrollbarHover;

    /// <summary>How the node takes the keyboard, kept across frames so focus is known before the node is built.</summary>
    public FocusKind FocusKind;

    public Box(ulong key)
    {
        Key = key;
        Node.Context = this;
    }

    /// <summary>Takes a pruned box for a new key, clearing the state that outlives a frame.</summary>
    public void Recycle(ulong key)
    {
        Key = key;
        LastFrame = 0;
        Rect = default;
        ScrollY = 0;
        ScrollTarget = 0;
        ContentHeight = 0;
        ScrollFrom = 0;
        ScrollTo = 0;
        ScrollElapsed = 0;
        ScrollbarHover = 0;
        FocusKind = FocusKind.None;
        Text = null;
    }

    public string? Text
    {
        get;
        set
        {
            if (field == value)
            {
                return;
            }

            field = value;
            Node.MeasureFunc = value is null ? null : MeasureTextFunc;
            Node.MarkDirty();
        }
    }

    private static readonly MeasureFunc MeasureTextFunc = MeasureText;

    private static LayoutSize MeasureText(LayoutNode node, float width, MeasureMode widthMode, float height, MeasureMode heightMode)
    {
        var box = (Box)node.Context;
        var font = box.Font!;
        // Whole pixels, so layout rounding does not cut the text short
        var measured = MathF.Ceiling(font.Measure(box.Text));

        if (widthMode != MeasureMode.Undefined)
        {
            measured = Math.Min(measured, width);
        }

        return new LayoutSize(measured, font.LineHeight);
    }

    public void Reset()
    {
        Spec = default;
        Flags = BoxFlags.None;
        Cursor = UiCursor.Default;
        PendingText = null;
        TextAlignX = 0;
        TextAlignY = 0;
        Commands.Clear();
        BackgroundCount = 0;
        Children.Clear();
    }
}

/// <summary>
/// Handle to a node built this frame. Setters chain, <see cref="Enter"/> makes it the parent of the nodes built inside its scope.
/// </summary>
internal readonly struct Node(Ui ui, Box box)
{
    internal Box Box => box;

    /// <summary>Rect from the previous frame, in framebuffer pixels.</summary>
    public RectI Rect => box.Rect;

    public float ScrollOffset => box.ScrollY;

    /// <summary>Whether the scroll target is at the end of the content, as of the last layout.</summary>
    public bool IsScrolledToEnd => box.ScrollTarget >= box.ContentHeight - box.Rect.Height - 1;

    /// <summary>Shows the end of the content after this frame's layout without easing, as a log follows new lines.</summary>
    public void ScrollToEnd()
    {
        box.ScrollTarget = float.MaxValue;
        box.SnapScroll = true;
    }

    public NodeScope Enter() => ui.Enter(box);

    public Node Width(Size width)
    {
        box.Spec.Width = width;
        return this;
    }

    public Node Height(Size height)
    {
        box.Spec.Height = height;
        return this;
    }

    public Node Size(Size width, Size height)
    {
        box.Spec.Width = width;
        box.Spec.Height = height;
        return this;
    }

    public Node Expand() => Size(FastUi.Size.Expand(), FastUi.Size.Expand());
    public Node ExpandWidth(float weight = 1) => Width(FastUi.Size.Expand(weight));
    public Node ExpandHeight(float weight = 1) => Height(FastUi.Size.Expand(weight));

    public Node FlowDir(Axis axis)
    {
        box.Spec.Flow = axis;
        return this;
    }

    /// <summary>
    /// Places the node over its parent at distances from the given edges instead of in the flow, drawn after the
    /// parent's own content and taking the cursor from it. Unset edges are free.
    /// </summary>
    public Node Absolute(float? left = null, float? top = null, float? right = null, float? bottom = null)
    {
        box.Spec.Absolute = true;
        box.Spec.Inset = new Vector4(left ?? float.NaN, top ?? float.NaN, right ?? float.NaN, bottom ?? float.NaN);
        return this;
    }

    public Node Gap(float gap)
    {
        box.Spec.Gap = gap;
        return this;
    }

    public Node Padding(float all) => Padding(all, all);

    public Node Padding(float x, float y)
    {
        box.Spec.PaddingLeft = x;
        box.Spec.PaddingRight = x;
        box.Spec.PaddingTop = y;
        box.Spec.PaddingBottom = y;
        return this;
    }

    public Node PaddingX(float x)
    {
        box.Spec.PaddingLeft = x;
        box.Spec.PaddingRight = x;
        return this;
    }

    public Node PaddingY(float y)
    {
        box.Spec.PaddingTop = y;
        box.Spec.PaddingBottom = y;
        return this;
    }

    public Node PaddingLeft(float left)
    {
        box.Spec.PaddingLeft = left;
        return this;
    }

    public Node PaddingRight(float right)
    {
        box.Spec.PaddingRight = right;
        return this;
    }

    public Node PaddingTop(float top)
    {
        box.Spec.PaddingTop = top;
        return this;
    }

    public Node PaddingBottom(float bottom)
    {
        box.Spec.PaddingBottom = bottom;
        return this;
    }

    public Node MarginX(float x)
    {
        box.Spec.MarginLeft = x;
        box.Spec.MarginRight = x;
        return this;
    }

    public Node MarginTop(float top)
    {
        box.Spec.MarginTop = top;
        return this;
    }

    public Node MarginBottom(float bottom)
    {
        box.Spec.MarginBottom = bottom;
        return this;
    }

    public Node MarginLeft(float left)
    {
        box.Spec.MarginLeft = left;
        return this;
    }

    public Node MarginRight(float right)
    {
        box.Spec.MarginRight = right;
        return this;
    }

    /// <summary>Aligns children on both axes, 0 at the start, 0.5 centered, 1 at the end.</summary>
    public Node AlignContent(float align)
    {
        box.Spec.AlignX = align;
        box.Spec.AlignY = align;
        return this;
    }

    public Node AlignContentX(float align)
    {
        box.Spec.AlignX = align;
        return this;
    }

    public Node AlignContentY(float align)
    {
        box.Spec.AlignY = align;
        return this;
    }

    public Node SpaceBetween()
    {
        box.Spec.SpaceBetween = true;
        return this;
    }

    /// <summary>Clips children to this node.</summary>
    public Node Clip()
    {
        box.Flags |= BoxFlags.Clip;
        return this;
    }

    /// <summary>Scrolls children vertically with the mouse wheel and clips them.</summary>
    public Node ScrollY()
    {
        box.Flags |= BoxFlags.Scroll | BoxFlags.Clip;
        return this;
    }

    public Node TextColor(uint color)
    {
        box.TextColor = color;
        return this;
    }

    public Node TextAlign(float x, float y = 0)
    {
        box.TextAlignX = x;
        box.TextAlignY = y;
        return this;
    }

    /// <summary>Fills the node behind its other draws, even ones added before this call, such as hover states set after an icon.</summary>
    public Node Background(uint color, float radius = 0)
        => AddBackground(new DrawCommand { Kind = DrawKind.Fill, WholeNode = true, Color = color, Color2 = color, Radius = radius });

    /// <inheritdoc cref="Background"/>
    public Node Gradient(uint top, uint bottom, float radius = 0)
        => AddBackground(new DrawCommand { Kind = DrawKind.Fill, WholeNode = true, Color = top, Color2 = bottom, Radius = radius });

    private Node AddBackground(in DrawCommand command)
    {
        box.Commands.Insert(box.BackgroundCount, command);
        box.BackgroundCount++;
        return this;
    }

    public Node Border(uint color, float thickness = 1, float radius = 0)
        => Add(new DrawCommand { Kind = DrawKind.Stroke, WholeNode = true, Color = color, Thickness = thickness, Radius = radius });

    /// <summary>Soft shadow behind the node, moved down by <paramref name="offsetY"/>.</summary>
    public Node Shadow(uint color, float softness, float radius = 0, float offsetY = 0)
        => Add(new DrawCommand { Kind = DrawKind.Shadow, WholeNode = true, Color = color, Thickness = softness, Radius = radius, Y = offsetY });

    /// <summary>Fills a rect given relative to the node's top-left corner.</summary>
    public Node FillRect(float x, float y, float width, float height, uint color, float radius = 0)
        => FillGradient(x, y, width, height, color, color, radius);

    public Node FillGradient(float x, float y, float width, float height, uint top, uint bottom, float radius = 0)
        => Add(new DrawCommand { Kind = DrawKind.Fill, Color = top, Color2 = bottom, Radius = radius, X = x, Y = y, Width = width, Height = height });

    /// <summary>Stretches a region of an external GL 2D texture over the node, see <see cref="DrawList.Texture"/>.</summary>
    public Node Texture(uint texture, Vector4 uv, bool opaque = false, float radius = 0)
        => Add(new DrawCommand { Kind = DrawKind.Texture, Texture = texture, Uv = uv, Color = 0xFFFFFFFF, WholeNode = true, Opaque = opaque, Radius = radius });

    /// <summary>Stretches a region of a <see cref="FastUi.LiveTexture"/> over the node, whose new images show without a build.</summary>
    public Node Texture(LiveTexture texture, Vector4 uv, bool opaque = false, float radius = 0)
        => Add(new DrawCommand { Kind = DrawKind.Texture, LiveTexture = texture, Uv = uv, Color = 0xFFFFFFFF, WholeNode = true, Opaque = opaque, Radius = radius });

    /// <summary>Draws an atlas image centered in the node at its pixel size.</summary>
    public Node Image(in AtlasImage image, uint tint = 0xFFFFFFFF)
        => Add(new DrawCommand { Kind = DrawKind.Image, Image = image, Color = tint, WholeNode = true });

    public Node StrokeRect(float x, float y, float width, float height, uint color, float thickness = 1, float radius = 0)
        => Add(new DrawCommand { Kind = DrawKind.Stroke, Color = color, Thickness = thickness, Radius = radius, X = x, Y = y, Width = width, Height = height });

    /// <summary>Covers the node's corners outside a rounding of <paramref name="radius"/> in <paramref name="behind"/>, rounding what was drawn there earlier.</summary>
    public Node MaskCorners(uint behind, float radius)
        => Add(new DrawCommand { Kind = DrawKind.MaskCorners, WholeNode = true, Color = behind, Radius = radius });

    /// <summary>Runs after layout with the node rect; pass a cached delegate to stay allocation free.</summary>
    public Node OnDraw(Action<RectI, DrawList> draw)
        => Add(new DrawCommand { Kind = DrawKind.Custom, Custom = draw });

    private Node Add(in DrawCommand command)
    {
        box.Commands.Add(command);
        return this;
    }

    public bool OnHover()
    {
        box.Flags |= BoxFlags.Hoverable;
        return ui.IsHot(box);
    }

    /// <summary>Asks for a cursor shape while the node is hovered or dragged.</summary>
    public Node Cursor(UiCursor cursor)
    {
        box.Flags |= BoxFlags.Hoverable;
        box.Cursor = cursor;
        return this;
    }

    /// <summary>True while the node is held after being pressed, with the cursor travel since the press in logical pixels.</summary>
    public bool OnDrag(out Vector2 delta) => ui.IsDragged(box, out delta);

    /// <summary>
    /// True on the frame the node is pressed. A touch in scrolling content acts on release instead, as a tap, so a
    /// finger that pans the content presses nothing.
    /// </summary>
    public bool OnPress()
    {
        if (ui.Input.Touch && ui.IsOverScrollable)
        {
            return ui.IsClicked(box);
        }

        box.Flags |= BoxFlags.Clickable;
        return ui.Reported(ui.IsHot(box) && ui.Input.MousePressed);
    }

    public bool OnClick() => ui.IsClicked(box);

    /// <summary>True on the frame the right button is pressed over the node, as for opening a context menu.</summary>
    public bool OnRightClick()
    {
        box.Flags |= BoxFlags.Hoverable;
        return ui.Reported(ui.IsHot(box) && ui.Input.RightPressed);
    }

    public bool OnDoubleClick()
    {
        box.Flags |= BoxFlags.Clickable;
        return ui.Reported(ui.IsHot(box) && ui.Input.DoubleClick);
    }

    /// <summary>
    /// Makes the node a stop for Tab and Shift+Tab that a press inside it also focuses; returns true while it has the
    /// keyboard focus. Build stops in reading order, which is the order Tab visits them.
    /// </summary>
    public bool Focusable(FocusKind kind = FocusKind.Control) => ui.SetFocusable(box, kind);

    /// <summary>Keeps Tab and Shift+Tab among the focusable nodes built inside this one, as for a dialog; call before building them.</summary>
    public Node TrapFocus()
    {
        ui.TrapFocus(box);
        return this;
    }

    /// <summary>True when clicked, or when Enter or Space is pressed while the node has the keyboard focus.</summary>
    public bool OnActivate()
    {
        var focused = Focusable();
        var clicked = OnClick();
        return clicked || (focused && ui.TakeActivation());
    }

    /// <summary>Scrolls the least distance that shows the given band of content, in framebuffer pixels.</summary>
    public void ScrollIntoView(float top, float height) => Ui.ScrollIntoView(box, top, height);

    public void ResetScroll()
    {
        box.ScrollY = 0;
        box.ScrollTarget = 0;
    }
}

/// <summary>Restores the parent node, text style and id scope when disposed.</summary>
internal readonly struct NodeScope(Ui ui) : IDisposable
{
    public void Dispose() => ui.Exit();
}

/// <summary>
/// Immediate mode UI over a retained flexbox tree. Nodes are identified by call site, parent and
/// occurrence; their layout nodes persist, and unchanged style values do not trigger relayout.
/// Draws are recorded per node and resolved after layout, while hit testing uses the previous frame.
/// </summary>
internal sealed class Ui
{
    // Seconds a wheel notch eases over
    private const float ScrollDuration = 0.12f;
    private const ulong RootKey = 0x9E3779B97F4A7C15;
    private const ulong AnimationSalt = 0xA5A5A5A5A5A5A5A5;

    private readonly record struct ScopeState(Box Parent, uint TextColor, Font? Font, ulong IdSalt);

    private struct AnimationState
    {
        public float Value;
        public uint LastFrame;
    }

    private readonly Dictionary<ulong, Box> Boxes = [];
    private readonly Dictionary<ulong, int> Occurrences = [];
    private readonly Dictionary<ulong, AnimationState> Animations = [];
    private readonly Stack<ScopeState> Scopes = new();
    private readonly List<Box> BuiltThisFrame = [];
    private readonly List<ulong> Pruned = [];

    /// <summary>Frames a box that was not built is kept before it is dropped.</summary>
    private const int RetainFrames = 120;

    private readonly Stack<Box> FreeBoxes = [];

    private Box Current = null!;
    private Box Root = null!;
    private uint CurrentTextColor = 0xFFFFFFFF;
    private Font? CurrentFont;
    private ulong IdSalt;
    private uint Frame;

    // Frame the last overlay was built in
    private uint LastOverlayFrame;

    /// <summary>Number of the frame being built, increasing by one each frame.</summary>
    public uint FrameNumber => Frame;
    private ulong HotKey;
    private bool HotIsClickable;
    private ulong ActiveKey;
    private ulong ScrollKey;

    /// <summary>Node last pressed in scrolling content, the scroll box holding it, and the node top in framebuffer pixels when pressed; 0 when none.</summary>
    private ulong AnchorKey;
    private ulong AnchorScrollKey;
    private int AnchorY;

    /// <summary>Scroll box whose scrollbar strip is under the cursor, and the one whose thumb is being dragged.</summary>
    private ulong ScrollbarKey;
    private ulong DraggedScrollbarKey;

    /// <summary>Node with the keyboard focus, and the caret and the selection's other end as char indices when it takes text.</summary>
    private ulong FocusKey;
    private int Caret;
    private int Anchor;

    /// <summary>Text field the undo history belongs to, its earlier and undone states, and whether the last edit was typing, which later typing joins.</summary>
    private ulong UndoKey;
    private readonly List<TextState> UndoStates = [];
    private readonly List<TextState> RedoStates = [];
    private bool LastEditTyped;

    private readonly record struct TextState(string Text, int Caret, int Anchor);

    private bool HasSelection => Anchor != Caret;

    /// <summary>Whether a press in the focused field placed the caret, so a drag moves it, as a double-click selects a word instead.</summary>
    private bool DragSelecting;

    /// <summary>Focusable nodes built this frame in build order, the order Tab visits them.</summary>
    private readonly List<ulong> FocusOrder = [];

    /// <summary>Modal node built this frame that keeps Tab inside it, 0 for none, and the range of <see cref="FocusOrder"/> built inside it.</summary>
    private ulong TrapKey;
    private int TrapStart;
    private int TrapEnd;

    /// <summary>Innermost focusable node under the cursor, which a press focuses.</summary>
    private ulong HotFocusKey;

    /// <summary>Whether <see cref="Focus"/> moved the focus this frame, so the focused node scrolls into view.</summary>
    private bool RevealFocus;

    /// <summary>Whether focus last moved by keyboard, which shows the focus ring until the next press.</summary>
    private bool FocusVisible;

    /// <summary>Node held since a press through <see cref="Node.OnDrag"/>, and the cursor position at that press.</summary>
    private ulong DragKey;
    private Vector2 DragStart;

    /// <summary>Whether a touch drag in scrolling content waits for the finger to move sideways before the node takes it.</summary>
    private bool DragAwaitsDirection;

    /// <summary>Finger travel in logical pixels that tells a drag or pan from a tap.</summary>
    private const float TouchSlop = 8;

    /// <summary>Cursor distance below the dragged thumb's top edge, in pixels.</summary>
    private float ThumbGrabOffset;

    /// <summary>Scroll box under a touch press, the cursor Y at that press and on the last frame, and whether the drag became a pan.</summary>
    private ulong PanKey;
    private float PanStartY;
    private float PanLastY;
    private bool Panning;

    /// <summary>Scrollbar strip width that takes the cursor, thumb widths at rest and hovered, and minimum thumb length, in logical pixels.</summary>
    private const float ScrollbarHitWidth = 12;
    private const float ThumbWidth = 4;
    private const float ThumbHoverWidth = 8;
    private const float MinThumbLength = 24;
    private int RootWidth;
    private int RootHeight;

    public InputState Input { get; } = new();
    public float Scale { get; set; } = 1f;

    /// <summary>Color of the ring around the node that Tab focused.</summary>
    public uint FocusRingColor { get; set; } = 0xFFFFFFFF;

    /// <summary>Set during a build when pixels changed outside the draw list, such as an external texture re-rendered.</summary>
    public bool ForcePresent { get; set; }

    /// <summary>Window actions, set by the host.</summary>
    public IHostWindow Window { get; set; } = null!;

    /// <summary>Whether the window has the keyboard focus, set by the host.</summary>
    public bool WindowFocused { get; set; } = true;

    /// <summary>Raised when the window is minimized, after which no frames are built until it is restored.</summary>
    public event Action? WindowMinimized;

    /// <summary>Raises <see cref="WindowMinimized"/>, called by the host.</summary>
    public void RaiseWindowMinimized() => WindowMinimized?.Invoke();

    public float DeltaTime { get; private set; }
    public bool WantsAnotherFrame { get; private set; }

    /// <summary>Builds another frame right after this one, for state that changes without input.</summary>
    public void RequestFrame() => WantsAnotherFrame = true;

    /// <summary>Seconds until the earliest frame asked for with <see cref="RequestFrameIn"/>, or infinity.</summary>
    public double NextTimedFrame { get; private set; } = double.PositiveInfinity;

    /// <summary>Builds a frame after a delay without building any before it, for state that changes with time alone.</summary>
    public void RequestFrameIn(double seconds) => NextTimedFrame = Math.Min(NextTimedFrame, seconds);
    /// <summary>Cursor for the dragged node, else the hovered one, with a hand over clickable nodes that ask for nothing else.</summary>
    public UiCursor WantedCursor
    {
        get
        {
            var key = DragKey != 0 ? DragKey : HotKey;

            if (key == 0 || !Boxes.TryGetValue(key, out var box))
            {
                return UiCursor.Default;
            }

            if (box.Cursor != UiCursor.Default)
            {
                return box.Cursor;
            }

            return HotIsClickable ? UiCursor.Hand : UiCursor.Default;
        }
    }

    /// <summary>The node that new nodes are added to.</summary>
    public Node CurrentNode => new(this, Current);

    public float Px(float logical) => MathF.Round(logical * Scale);

    /// <summary>Window size in framebuffer pixels.</summary>
    public int WindowWidth => RootWidth;
    public int WindowHeight => RootHeight;

    /// <summary>Whether a node asked this frame to hide the cursor and report unbounded motion, as for mouse look.</summary>
    public bool WantsCursorCaptured { get; private set; }

    /// <summary>Hides the cursor and reports unbounded motion until a frame no longer asks for it.</summary>
    public void CaptureCursor() => WantsCursorCaptured = true;

    /// <summary>Whether the focused control reads typed text.</summary>
    public bool WantsText { get; private set; }

    /// <summary>Caret of the focused text field in framebuffer pixels, which input methods open their windows at.</summary>
    public RectI CaretRect { get; private set; }

    /// <summary>Has the system deliver <see cref="InputState.Typed"/> characters after this frame, for a focused control that reads them.</summary>
    public void AcceptText() => WantsText = true;

    public void BeginFrame(int width, int height, float deltaTime)
    {
        Frame++;
        DeltaTime = Math.Min(deltaTime, 0.1f);
        WantsAnotherFrame = false;
        WantsCursorCaptured = false;
        WantsText = false;
        NextTimedFrame = double.PositiveInfinity;
        BuiltThisFrame.Clear();
        Occurrences.Clear();
        Scopes.Clear();
        FocusOrder.Clear();
        TrapKey = 0;
        IdSalt = 0;

        // A touch tap moves the cursor and presses in one batch, so hit test the press against the last layout
        if (Input.MousePressed || Input.RightPressed)
        {
            UpdateHot();
            StartAnchor();
        }

        Root = GetOrCreate(RootKey);
        Root.Reset();
        Root.LastFrame = Frame;
        RootWidth = width;
        RootHeight = height;
        BuiltThisFrame.Add(Root);
        Current = Root;
    }

    public Node Node([CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        => new(this, Create(SiteHash(file, line)));

    public Node Node(Size width, Size height, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        => new Node(this, Create(SiteHash(file, line))).Size(width, height);

    /// <summary>Whether an <see cref="Overlay"/> was built this frame or the last.</summary>
    public bool HasOverlay => Frame - LastOverlayFrame <= 1;

    /// <summary>
    /// A node over everything else at a window position in framebuffer pixels, for popups. It is drawn last, unclipped,
    /// and takes the cursor from the nodes under it; its identity still follows the current node.
    /// </summary>
    public Node Overlay(Vector2 position, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var parent = Current;
        Current = Root;
        var box = Create(Mix(SiteHash(file, line), parent.Key));
        Current = parent;
        box.Flags |= BoxFlags.Overlay;
        box.Spec.OverlayPosition = position;
        LastOverlayFrame = Frame;
        return new Node(this, box);
    }

    /// <summary>A node sized to its text, drawn with the current font and text color.</summary>
    public Node Text(string text, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var box = Create(SiteHash(file, line));
        box.PendingText = text;
        box.Font = CurrentFont ?? throw new InvalidOperationException("Call SetFont before building text.");
        box.TextColor = CurrentTextColor;
        return new Node(this, box);
    }

    /// <summary>
    /// Range of rows to build for a virtualized list inside a <see cref="Node.ScrollY"/> node, from its last scroll
    /// offset and height. Build spacers of <c>First * rowHeight</c> before and <c>(count - Last) * rowHeight</c> after.
    /// </summary>
    public (int First, int Last) VisibleRows(Node scroll, int count, float rowHeight, int overscan = 2)
    {
        var rowPixels = Px(rowHeight);

        // A list built for the first time has no rect yet, so assume it can fill the window
        var height = scroll.Rect.Height > 0 ? scroll.Rect.Height : RootHeight;
        var first = Math.Max(0, (int)(scroll.ScrollOffset / rowPixels) - overscan);
        var last = Math.Min(count, first + (int)MathF.Ceiling(height / rowPixels) + overscan * 2);
        return (first, last);
    }

    /// <summary>Mixes <paramref name="id"/> into the identity of nodes built inside the scope.</summary>
    public NodeScope PushId(int id)
    {
        Scopes.Push(new ScopeState(Current, CurrentTextColor, CurrentFont, IdSalt));
        IdSalt = Mix(IdSalt, (ulong)id + 1);
        return new NodeScope(this);
    }

    /// <summary>Sets the text color for following text until the enclosing scope exits.</summary>
    public void SetTextColor(uint color) => CurrentTextColor = color;

    /// <summary>Sets the font for following text until the enclosing scope exits.</summary>
    public void SetFont(Font font) => CurrentFont = font;

    public void DrawBackground(uint color, float radius = 0) => CurrentNode.Background(color, radius);
    public void DrawBorder(uint color, float thickness = 1, float radius = 0) => CurrentNode.Border(color, thickness, radius);
    public void DrawShadow(uint color, float softness, float radius = 0, float offsetY = 0) => CurrentNode.Shadow(color, softness, radius, offsetY);

    /// <summary>Draws text inside the current node, aligned within its content rect.</summary>
    public void DrawText(string text, float alignX = 0, float alignY = 0.5f)
    {
        Current.Commands.Add(new DrawCommand
        {
            Kind = DrawKind.Text,
            Text = text,
            Font = CurrentFont,
            Color = CurrentTextColor,
            AlignX = alignX,
            AlignY = alignY,
        });
    }

    /// <summary>
    /// Eases from 0 to 1 while <paramref name="value"/> is true and back while false, over <paramref name="duration"/> seconds.
    /// State is keyed like nodes: by call site, current node and occurrence.
    /// </summary>
    public float AnimateBool01(bool value, float duration = 0.12f, [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        var key = NextKey(SiteHash(file, line) ^ AnimationSalt);
        var target = value ? 1f : 0f;
        ref var state = ref CollectionsMarshal.GetValueRefOrAddDefault(Animations, key, out var exists);

        if (!exists)
        {
            state.Value = target;
        }

        state.LastFrame = Frame;

        if (state.Value != target)
        {
            var step = DeltaTime / duration;
            state.Value = value ? Math.Min(1, state.Value + step) : Math.Max(0, state.Value - step);
            WantsAnotherFrame = true;
        }

        var t = state.Value;
        return t * t * (3 - 2 * t);
    }

    internal NodeScope Enter(Box box)
    {
        Scopes.Push(new ScopeState(Current, CurrentTextColor, CurrentFont, IdSalt));
        Current = box;
        return new NodeScope(this);
    }

    internal void Exit()
    {
        if (Current.Key == TrapKey)
        {
            TrapEnd = FocusOrder.Count;
        }

        var scope = Scopes.Pop();
        Current = scope.Parent;
        CurrentTextColor = scope.TextColor;
        CurrentFont = scope.Font;
        IdSalt = scope.IdSalt;
    }

    internal bool IsHot(Box box) => HotKey == box.Key;

    /// <summary>Whether the cursor is over content that scrolls.</summary>
    internal bool IsOverScrollable => ScrollKey != 0;

    private FocusKind FocusedKind => FocusKey != 0 && Boxes.TryGetValue(FocusKey, out var box) ? box.FocusKind : FocusKind.None;

    /// <summary>Whether any node has the keyboard focus.</summary>
    public bool HasFocus => FocusKey != 0;

    /// <summary>Whether a text field has the keyboard focus.</summary>
    public bool TextFocused => FocusedKind == FocusKind.Text;

    /// <summary>
    /// Whether the focused node takes key presses, so views leave keys alone: a text field, a control that reads
    /// arrows, or any control that Tab moved focus to.
    /// </summary>
    public bool KeysTaken => FocusedKind switch
    {
        FocusKind.Text or FocusKind.Keys => true,
        FocusKind.Control => FocusVisible,
        _ => false,
    };

    /// <summary>Key of the node with the keyboard focus, 0 for none, for a popup that gives the focus back when it closes.</summary>
    internal ulong FocusedKey
    {
        get => FocusKey;
        set => FocusKey = value;
    }

    /// <summary>Gives a node the keyboard focus, with all of its text selected when it takes text.</summary>
    public void Focus(Node node)
    {
        FocusKey = node.Box.Key;
        RevealFocus = true;
        SelectAll();
    }

    internal bool SetFocusable(Box box, FocusKind kind)
    {
        if ((box.Flags & BoxFlags.Focusable) == 0)
        {
            box.Flags |= BoxFlags.Focusable;
            FocusOrder.Add(box.Key);
        }

        box.FocusKind = kind;
        return FocusKey == box.Key;
    }

    /// <summary>Keeps Tab and Shift+Tab among the focusable nodes built inside <paramref name="box"/> this frame, as for a dialog.</summary>
    internal void TrapFocus(Box box)
    {
        TrapKey = box.Key;
        TrapStart = FocusOrder.Count;
        TrapEnd = int.MaxValue;
    }

    /// <summary>Takes a pressed Shift+F10 or Menu key, which open the context menu of the focused list's selected row.</summary>
    internal bool TakeContextMenuKey() => (Input.Shift && Input.Take(UiKey.F10)) | Input.Take(UiKey.ContextMenu);

    /// <summary>Takes a pressed Enter or Space while the focus ring shows, which activate the focused control.</summary>
    internal bool TakeActivation() => FocusVisible && (Input.Take(UiKey.Enter) | Input.Take(UiKey.Space));

    /// <summary>
    /// A single line text input; returns true when <paramref name="text"/> changed. A press focuses it and places the
    /// caret, a drag or Shift selects, a double-click selects a word, and a press elsewhere or Escape leaves it. Ctrl+A,
    /// Ctrl+C, Ctrl+X and Ctrl+V select all, copy, cut and paste, Ctrl+Z and Ctrl+Y undo and redo, and Ctrl with the
    /// arrows or Backspace moves or deletes by word. <paramref name="submitted"/> is set when Enter leaves it.
    /// </summary>
    public bool TextField(Node field, ref string text, string placeholder, uint color, uint placeholderColor, uint caretColor, out bool submitted)
    {
        submitted = false;
        var box = field.Box;
        box.Flags |= BoxFlags.Clickable;
        box.Cursor = UiCursor.Text;
        SetFocusable(box, FocusKind.Text);
        var font = CurrentFont ?? throw new InvalidOperationException("Call SetFont before building a text field.");
        var textX = box.Rect.X + Px(box.Spec.PaddingLeft);

        if (Input.MousePressed)
        {
            if (HotKey == box.Key)
            {
                var extend = FocusKey == box.Key && Input.Shift;
                FocusKey = box.Key;
                ActiveKey = box.Key;
                Caret = CaretAt(font, text, Input.MouseX - textX);

                DragSelecting = !Input.DoubleClick;

                if (Input.DoubleClick)
                {
                    SelectWord(text);
                }
                else if (!extend)
                {
                    Anchor = Caret;
                }
            }
            else if (FocusKey == box.Key)
            {
                FocusKey = 0;
            }
        }
        else if (FocusKey == box.Key && ActiveKey == box.Key && Input.MouseDown && DragSelecting)
        {
            Caret = CaretAt(font, text, Input.MouseX - textX);
        }

        var focused = FocusKey == box.Key;

        if (focused && UndoKey != box.Key)
        {
            UndoKey = box.Key;
            UndoStates.Clear();
            RedoStates.Clear();
            LastEditTyped = false;
        }

        var changed = focused && Edit(ref text, out submitted);
        focused = FocusKey == box.Key;
        Caret = Math.Clamp(Caret, 0, text.Length);
        Anchor = Math.Clamp(Anchor, 0, text.Length);

        var lineHeight = font.PixelSize / Scale;
        var lineTop = ((box.Rect.Height / Scale) - lineHeight) / 2;

        if (focused)
        {
            AcceptText();
            var caretLeft = textX + (int)font.Measure(text.AsSpan(0, Caret));
            CaretRect = new RectI((int)caretLeft, box.Rect.Y, 1, box.Rect.Height);
        }

        if (focused && HasSelection && box.Rect.Height > 0)
        {
            var start = Math.Min(Anchor, Caret);
            var end = Math.Max(Anchor, Caret);
            var left = box.Spec.PaddingLeft + (font.Measure(text.AsSpan(0, start)) / Scale);
            var width = font.Measure(text.AsSpan(start, end - start)) / Scale;
            field.FillRect(left, lineTop, width, lineHeight, Rgba.WithAlpha(caretColor, 0.35f), 2);
        }

        using (field.Enter())
        {
            if (text.Length == 0)
            {
                Text(placeholder).TextColor(placeholderColor);
            }
            else
            {
                Text(text).TextColor(color);
            }
        }

        if (focused && !HasSelection && box.Rect.Height > 0)
        {
            var caretX = box.Spec.PaddingLeft + (font.Measure(text.AsSpan(0, Caret)) / Scale);
            field.FillRect(caretX, lineTop, 1, lineHeight, caretColor);
        }

        return changed;
    }

    private void SelectAll()
    {
        Anchor = 0;
        Caret = int.MaxValue;
    }

    private void SelectWord(string text)
    {
        Anchor = WordStart(text, Math.Min(Caret + 1, text.Length));
        Caret = WordEnd(text, Anchor);
    }

    private bool Edit(ref string text, out bool submitted)
    {
        Caret = Math.Clamp(Caret, 0, text.Length);
        Anchor = Math.Clamp(Anchor, 0, text.Length);
        var original = text;
        var before = new TextState(text, Caret, Anchor);
        var typed = false;
        submitted = false;

        // AltGr reports Ctrl+Alt, and its characters must not run the Ctrl chords on the same letters
        var ctrl = Input.Ctrl && !Input.Alt;

        foreach (var key in Input.Keys)
        {
            switch (key)
            {
                case UiKey.Escape:
                    FocusKey = 0;
                    break;
                case UiKey.Enter:
                    FocusKey = 0;
                    submitted = true;
                    break;
                case UiKey.A when ctrl:
                    Anchor = 0;
                    Caret = text.Length;
                    break;
                case UiKey.C when ctrl && HasSelection:
                    Clipboard.SetText(Selected(text));
                    break;
                case UiKey.X when ctrl && HasSelection:
                    Clipboard.SetText(Selected(text));
                    DeleteSelection(ref text);
                    break;
                case UiKey.V when ctrl:
                    Insert(ref text, Clipboard.GetText().ReplaceLineEndings(" "));
                    break;
                case UiKey.Z when ctrl && Input.Shift:
                case UiKey.Y when ctrl:
                    Restore(ref text, RedoStates, UndoStates);
                    before = new TextState(text, Caret, Anchor);
                    break;
                case UiKey.Z when ctrl:
                    Restore(ref text, UndoStates, RedoStates);
                    before = new TextState(text, Caret, Anchor);
                    break;
                case UiKey.Backspace or UiKey.Delete when HasSelection:
                    DeleteSelection(ref text);
                    break;
                case UiKey.Backspace when Caret > 0:
                    Anchor = ctrl ? WordStart(text, Caret) : Caret - 1;
                    DeleteSelection(ref text);
                    break;
                case UiKey.Delete when Caret < text.Length:
                    Anchor = ctrl ? WordEnd(text, Caret) : Caret + 1;
                    DeleteSelection(ref text);
                    break;
                case UiKey.Left:
                    MoveCaret(text, ctrl ? WordStart(text, Caret) : Caret - 1, Math.Min(Anchor, Caret));
                    break;
                case UiKey.Right:
                    MoveCaret(text, ctrl ? WordEnd(text, Caret) : Caret + 1, Math.Max(Anchor, Caret));
                    break;
                case UiKey.Home:
                    MoveCaret(text, 0, 0);
                    break;
                case UiKey.End:
                    MoveCaret(text, text.Length, text.Length);
                    break;
            }
        }

        // Escape only leaves the field, so a view or popup must not also act on it
        if (FocusKey == 0)
        {
            Input.Take(UiKey.Escape);
        }

        // Ctrl chords also arrive as characters on some layouts
        if (Input.Typed.Count > 0 && !ctrl)
        {
            Insert(ref text, new string(CollectionsMarshal.AsSpan(Input.Typed)));
            typed = true;
        }

        var changed = text != original;

        if (changed && before.Text != text && !(typed && LastEditTyped))
        {
            UndoStates.Add(before);
            RedoStates.Clear();
        }

        if (changed || Input.Keys.Count > 0)
        {
            LastEditTyped = typed && Input.Keys.Count == 0;
        }

        return changed;
    }

    /// <summary>
    /// Moves the caret to <paramref name="target"/>, extending the selection with Shift; without Shift a selection
    /// collapses to <paramref name="collapseTo"/> instead.
    /// </summary>
    private void MoveCaret(string text, int target, int collapseTo)
    {
        if (!Input.Shift && HasSelection)
        {
            Caret = collapseTo;
            Anchor = collapseTo;
            return;
        }

        Caret = Math.Clamp(target, 0, text.Length);

        if (!Input.Shift)
        {
            Anchor = Caret;
        }
    }

    /// <summary>Moves the newest state of <paramref name="from"/> into the field, keeping the current one in <paramref name="to"/>.</summary>
    private void Restore(ref string text, List<TextState> from, List<TextState> to)
    {
        if (from.Count == 0)
        {
            return;
        }

        to.Add(new TextState(text, Caret, Anchor));
        var state = from[^1];
        from.RemoveAt(from.Count - 1);
        text = state.Text;
        Caret = state.Caret;
        Anchor = state.Anchor;
        LastEditTyped = false;
    }

    private string Selected(string text)
    {
        var start = Math.Min(Anchor, Caret);
        return text[start..Math.Max(Anchor, Caret)];
    }

    private void DeleteSelection(ref string text)
    {
        var start = Math.Clamp(Math.Min(Anchor, Caret), 0, text.Length);
        var end = Math.Clamp(Math.Max(Anchor, Caret), 0, text.Length);
        text = text.Remove(start, end - start);
        Caret = start;
        Anchor = start;
    }

    private void Insert(ref string text, string inserted)
    {
        Caret = Math.Clamp(Caret, 0, text.Length);
        Anchor = Math.Clamp(Anchor, 0, text.Length);
        DeleteSelection(ref text);
        text = text.Insert(Caret, inserted);
        Caret += inserted.Length;
        Anchor = Caret;
    }

    /// <summary>Start of the word before <paramref name="index"/>, skipping separators right before it.</summary>
    private static int WordStart(string text, int index)
    {
        while (index > 0 && !char.IsLetterOrDigit(text[index - 1]))
        {
            index--;
        }

        while (index > 0 && char.IsLetterOrDigit(text[index - 1]))
        {
            index--;
        }

        return index;
    }

    /// <summary>End of the word after <paramref name="index"/>, skipping separators right after it.</summary>
    private static int WordEnd(string text, int index)
    {
        while (index < text.Length && !char.IsLetterOrDigit(text[index]))
        {
            index++;
        }

        while (index < text.Length && char.IsLetterOrDigit(text[index]))
        {
            index++;
        }

        return index;
    }

    /// <summary>Char index nearest to <paramref name="x"/> framebuffer pixels from the text's start.</summary>
    private static int CaretAt(Font font, string text, float x)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var left = font.Measure(text.AsSpan(0, i));
            var right = font.Measure(text.AsSpan(0, i + 1));

            if (x < (left + right) / 2)
            {
                return i;
            }
        }

        return text.Length;
    }

    internal bool IsDragged(Box box, out Vector2 delta)
    {
        box.Flags |= BoxFlags.Clickable;

        if (IsHot(box) && Input.MousePressed)
        {
            DragKey = box.Key;
            DragStart = new Vector2(Input.MouseX, Input.MouseY);
            DragAwaitsDirection = Input.Touch && ScrollKey != 0;
        }

        if (DragKey != box.Key)
        {
            delta = default;
            return false;
        }

        delta = (new Vector2(Input.MouseX, Input.MouseY) - DragStart) / Scale;

        // A tap still counts once, a sideways move takes the drag, and a vertical one is left to PanTouch
        if (DragAwaitsDirection)
        {
            if (Input.MouseReleased)
            {
                return true;
            }

            if (MathF.Abs(delta.X) < TouchSlop)
            {
                return false;
            }

            DragAwaitsDirection = false;
        }

        return Input.MouseDown;
    }

    internal bool IsClicked(Box box)
    {
        box.Flags |= BoxFlags.Clickable;

        if (HotKey != box.Key)
        {
            return false;
        }

        if (Input.MousePressed)
        {
            ActiveKey = box.Key;
        }

        return Reported(Input.MouseReleased && ActiveKey == box.Key);
    }

    /// <summary>Builds once more after an interaction a node reports, as its handler may change state drawn earlier this frame.</summary>
    internal bool Reported(bool interaction)
    {
        WantsAnotherFrame |= interaction;
        return interaction;
    }

    private Box Create(ulong site)
    {
        var box = GetOrCreate(NextKey(site));

        if (box.LastFrame == Frame)
        {
            throw new InvalidOperationException("Node key collision; wrap the call in PushId.");
        }

        box.Reset();
        box.LastFrame = Frame;
        Current.Children.Add(box);
        BuiltThisFrame.Add(box);
        return box;
    }

    /// <summary>Key from the current node, id scope, call site and how often that site ran under this parent this frame.</summary>
    private ulong NextKey(ulong site)
    {
        var slot = Mix(Mix(Current.Key, IdSalt), site);
        ref var occurrence = ref CollectionsMarshal.GetValueRefOrAddDefault(Occurrences, slot, out _);
        var key = Mix(slot, (ulong)occurrence);
        occurrence++;
        return key;
    }

    /// <summary>Box for a key not seen before, reusing a pruned one so scrolling virtualized lists does not allocate.</summary>
    private Box NewBox(ulong key)
    {
        if (!FreeBoxes.TryPop(out var box))
        {
            return new Box(key);
        }

        box.Recycle(key);
        return box;
    }

    private Box GetOrCreate(ulong key)
    {
        ref var box = ref CollectionsMarshal.GetValueRefOrAddDefault(Boxes, key, out var exists);

        if (!exists)
        {
            box = NewBox(key);
        }

        return box!;
    }

    /// <summary>CallerFilePath strings are interned literals, so their identity hash is stable for the process.</summary>
    private static ulong SiteHash(string file, int line) => Mix((ulong)RuntimeHelpers.GetHashCode(file), (ulong)line);

    private static ulong Mix(ulong a, ulong b)
    {
        var hash = (a ^ b) * 0xFF51AFD7ED558CCD;
        hash ^= hash >> 33;
        hash *= 0xC4CEB9FE1A85EC53;
        return hash ^ (hash >> 33);
    }

    public void EndFrame(DrawList drawList)
    {
        Root.Style.Width = RootWidth;
        Root.Style.Height = RootHeight;
        ApplySpec(Root, Axis.Y, parentScrolls: false);
        SyncTree();
        Root.Node.CalculateLayout(RootWidth, RootHeight);
        PlaceRects(Root, 0, 0);

        if (KeepAnchor())
        {
            PlaceRects(Root, 0, 0);
        }

        UpdateHot();
        UpdateFocus();
        UpdateScroll();
        PruneAnimations();
        Draw(Root, drawList);

        foreach (var child in Root.Children)
        {
            if ((child.Flags & BoxFlags.Overlay) != 0)
            {
                Draw(child, drawList);
            }
        }

        if (Input.MouseReleased)
        {
            ActiveKey = 0;
            DragKey = 0;
        }

        Input.EndFrame();
    }

    private void ApplySpec(Box box, Axis parentFlow, bool parentScrolls)
    {
        ref var spec = ref box.Spec;
        var style = box.Style;

        if (box != Root)
        {
            // Content of a scroll box overflows and scrolls rather than shrinking to fit
            ApplyAxis(style, spec.Width, Dimension.Width, isMainAxis: parentFlow == Axis.X, canShrink: true);
            ApplyAxis(style, spec.Height, Dimension.Height, isMainAxis: parentFlow == Axis.Y, canShrink: !parentScrolls);
        }

        style.FlexDirection = spec.Flow == Axis.X ? FlexDirection.Row : FlexDirection.Column;
        style.SetGap(Gutter.All, Px(spec.Gap));
        style.SetPadding(Edge.Left, Px(spec.PaddingLeft));
        style.SetPadding(Edge.Top, Px(spec.PaddingTop));
        style.SetPadding(Edge.Right, Px(spec.PaddingRight));
        style.SetPadding(Edge.Bottom, Px(spec.PaddingBottom));
        style.SetMargin(Edge.Left, Px(spec.MarginLeft));
        style.SetMargin(Edge.Top, Px(spec.MarginTop));
        style.SetMargin(Edge.Right, Px(spec.MarginRight));
        style.SetMargin(Edge.Bottom, Px(spec.MarginBottom));

        var mainAlign = spec.Flow == Axis.X ? spec.AlignX : spec.AlignY;
        var crossAlign = spec.Flow == Axis.X ? spec.AlignY : spec.AlignX;
        style.JustifyContent = spec.SpaceBetween ? Justify.SpaceBetween : ToJustify(mainAlign);
        style.AlignItems = ToAlign(crossAlign);

        box.Text = box.PendingText;

        if ((box.Flags & BoxFlags.Overlay) != 0)
        {
            style.PositionType = PositionType.Absolute;
            style.SetPosition(Edge.Left, StyleLength.Points(spec.OverlayPosition.X));
            style.SetPosition(Edge.Top, StyleLength.Points(spec.OverlayPosition.Y));
            style.SetPosition(Edge.Right, StyleLength.Undefined);
            style.SetPosition(Edge.Bottom, StyleLength.Undefined);
        }
        else if (spec.Absolute)
        {
            style.PositionType = PositionType.Absolute;
            SetInset(style, Edge.Left, spec.Inset.X);
            SetInset(style, Edge.Top, spec.Inset.Y);
            SetInset(style, Edge.Right, spec.Inset.Z);
            SetInset(style, Edge.Bottom, spec.Inset.W);
        }
        else
        {
            // A recycled box can carry insets from an absolute owner, which offset a relative box
            style.PositionType = PositionType.Relative;
            style.SetPosition(Edge.Left, StyleLength.Undefined);
            style.SetPosition(Edge.Top, StyleLength.Undefined);
            style.SetPosition(Edge.Right, StyleLength.Undefined);
            style.SetPosition(Edge.Bottom, StyleLength.Undefined);
        }

        var scrolls = (box.Flags & BoxFlags.Scroll) != 0;

        foreach (var child in box.Children)
        {
            ApplySpec(child, spec.Flow, scrolls);
        }
    }

    private void SetInset(LayoutStyle style, Edge edge, float inset)
    {
        style.SetPosition(edge, float.IsNaN(inset) ? StyleLength.Undefined : StyleLength.Points(Px(inset)));
    }

    private void ApplyAxis(LayoutStyle style, Size size, Dimension dimension, bool isMainAxis, bool canShrink)
    {
        var length = size.Kind switch
        {
            SizeKind.Pixels => StyleLength.Points(Px(size.Value)),
            SizeKind.Percent => StyleLength.Percent(size.Value),
            _ => StyleLength.Auto,
        };

        style.SetDimension(dimension, length);

        if (!isMainAxis)
        {
            style.AlignSelf = size.Kind == SizeKind.Expand ? Align.Stretch : Align.Auto;
            style.SetMinDimension(dimension, StyleLength.Undefined);
            return;
        }

        var flexible = size.Kind is SizeKind.Fit or SizeKind.Expand;
        style.FlexGrow = size.Kind == SizeKind.Expand ? size.Value : 0;
        style.FlexShrink = flexible && canShrink ? 1 : 0;
        style.FlexBasis = size.Kind == SizeKind.Expand ? StyleLength.Zero : StyleLength.Auto;
        style.SetMinDimension(dimension, flexible ? StyleLength.Zero : StyleLength.Undefined);
    }

    private static Justify ToJustify(float align)
    {
        if (align < 0.25f)
        {
            return Justify.FlexStart;
        }

        return align > 0.75f ? Justify.FlexEnd : Justify.Center;
    }

    private static Align ToAlign(float align)
    {
        if (align < 0.25f)
        {
            return Align.FlexStart;
        }

        return align > 0.75f ? Align.FlexEnd : Align.Center;
    }

    /// <summary>Makes each layout node's children match this frame's build order and drops nodes that were not built.</summary>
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
            if (box.LastFrame == Frame)
            {
                continue;
            }

            box.Node.Owner?.RemoveChild(box.Node);

            // Virtualized lists change their row count while scrolling, so keep unused boxes around for reuse
            if (Frame - box.LastFrame > RetainFrames)
            {
                Pruned.Add(key);
            }
        }

        foreach (var key in Pruned)
        {
            Boxes.Remove(key, out var box);
            FreeBoxes.Push(box!);
        }

        Pruned.Clear();
    }

    private void PruneAnimations()
    {
        foreach (var (key, state) in Animations)
        {
            if (state.LastFrame != Frame)
            {
                Pruned.Add(key);
            }
        }

        foreach (var key in Pruned)
        {
            Animations.Remove(key);
        }

        Pruned.Clear();
    }

    private void PlaceRects(Box box, float parentX, float parentY)
    {
        var node = box.Node;
        var x = parentX + node.LayoutLeft;
        var y = parentY + node.LayoutTop;
        // Snap edges rather than sizes, so neighbours share their edge pixel
        var left = DrawList.Snap(x);
        var top = DrawList.Snap(y);
        var rect = new RectI((int)left, (int)top, (int)(DrawList.Snap(x + node.LayoutWidth) - left), (int)(DrawList.Snap(y + node.LayoutHeight) - top));

        // Virtualized lists pick rows from this rect, so rebuild once a scroll area changes size
        if ((box.Flags & BoxFlags.Scroll) != 0 && (rect.Width != box.Rect.Width || rect.Height != box.Rect.Height))
        {
            WantsAnotherFrame = true;
        }

        box.Rect = rect;

        if (box.Children.Count == 0)
        {
            return;
        }

        var childY = y - DrawList.Snap(box.ScrollY);
        var contentBottom = 0f;

        foreach (var child in box.Children)
        {
            PlaceRects(child, x, childY);
            contentBottom = Math.Max(contentBottom, child.Node.LayoutTop + child.Node.LayoutHeight);
        }

        box.ContentHeight = contentBottom + node.LayoutPadding(PhysicalEdge.Bottom);
    }

    private void ClearHot()
    {
        HotKey = 0;
        HotIsClickable = false;
        HotFocusKey = 0;
        ScrollKey = 0;
        ScrollbarKey = 0;
    }

    private void UpdateHot()
    {
        var previousHot = HotKey;
        ClearHot();
        var window = new RectI(0, 0, RootWidth, RootHeight);
        FindHot(Root, window);

        foreach (var child in Root.Children)
        {
            if ((child.Flags & BoxFlags.Overlay) == 0 || !child.Rect.Contains(Input.MouseX, Input.MouseY))
            {
                continue;
            }

            ClearHot();
            FindHotIn(child, window);
        }

        // While a drag holds the mouse, nothing else hovers
        if (DragKey != 0 || DraggedScrollbarKey != 0)
        {
            HotKey = DragKey;
            HotIsClickable = false;
        }

        // A finger hovers only what it holds or just released, and nothing while it pans
        if (Input.Touch && (Panning || !(Input.MouseDown || Input.MouseReleased)))
        {
            HotKey = 0;
            HotIsClickable = false;
        }

        // This frame was built against the old hot node, rebuild so hover shows without waiting for the next event
        WantsAnotherFrame |= previousHot != HotKey;
    }

    private void FindHot(Box box, RectI clip)
    {
        if ((box.Flags & BoxFlags.Overlay) != 0)
        {
            return;
        }

        FindHotIn(box, clip);
    }

    private void FindHotIn(Box box, RectI clip)
    {
        if (!clip.Contains(Input.MouseX, Input.MouseY) || !box.Rect.Contains(Input.MouseX, Input.MouseY))
        {
            return;
        }

        if ((box.Flags & (BoxFlags.Hoverable | BoxFlags.Clickable)) != 0)
        {
            HotKey = box.Key;
            HotIsClickable = (box.Flags & BoxFlags.Clickable) != 0;
        }

        if ((box.Flags & BoxFlags.Focusable) != 0)
        {
            HotFocusKey = box.Key;
        }

        if ((box.Flags & BoxFlags.Scroll) != 0)
        {
            ScrollKey = box.Key;

            // The scrollbar strip takes the cursor, so rows under it do not hover
            if (box.ContentHeight > box.Rect.Height && Input.MouseX >= box.Rect.Right - Px(ScrollbarHitWidth))
            {
                ScrollbarKey = box.Key;
                HotKey = 0;
                HotIsClickable = false;
                return;
            }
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

    /// <summary>Focuses the node under a press or the next Tab stop, and drops focus from a node no longer built.</summary>
    private void UpdateFocus()
    {
        if (Input.MousePressed || Input.RightPressed)
        {
            FocusKey = HotFocusKey;
            FocusVisible = false;
        }
        else if (FocusKey != 0 && !FocusOrder.Contains(FocusKey))
        {
            FocusKey = 0;
        }

        if (RevealFocus)
        {
            RevealFocus = false;
            RevealFocused(Root, null);
        }

        var first = 0;
        var count = FocusOrder.Count;

        if (TrapKey != 0)
        {
            first = TrapStart;
            count = Math.Min(TrapEnd, FocusOrder.Count) - TrapStart;
        }

        if (Input.Ctrl || Input.Alt || count <= 0 || !Input.Take(UiKey.Tab))
        {
            return;
        }

        var step = Input.Shift ? -1 : 1;
        var index = FocusOrder.IndexOf(FocusKey, first, count) - first;

        if (index < 0)
        {
            index = step > 0 ? -1 : count;
        }

        FocusKey = FocusOrder[first + ((index + step + count) % count)];
        FocusVisible = true;
        WantsAnotherFrame = true;

        if (FocusedKind == FocusKind.Text)
        {
            SelectAll();
        }

        RevealFocused(Root, null);
    }

    /// <summary>Scrolls the innermost scroll box around the focused node to show it; returns true once found.</summary>
    private bool RevealFocused(Box box, Box? scroller)
    {
        if (box.Key == FocusKey)
        {
            if (scroller != null)
            {
                ScrollIntoView(scroller, box.Rect.Y - scroller.Rect.Y + scroller.ScrollY, box.Rect.Height);
            }

            return true;
        }

        if ((box.Flags & BoxFlags.Scroll) != 0)
        {
            scroller = box;
        }

        foreach (var child in box.Children)
        {
            if (RevealFocused(child, scroller))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Scrolls <paramref name="box"/> the least distance that shows the given band of content, in framebuffer pixels.</summary>
    internal static void ScrollIntoView(Box box, float top, float height)
    {
        if (top < box.ScrollTarget)
        {
            box.ScrollTarget = top;
        }
        else if (top + height > box.ScrollTarget + box.Rect.Height)
        {
            box.ScrollTarget = top + height - box.Rect.Height;
        }
    }

    /// <summary>Remembers where the node under a press sits in its scroll box, unless that box is still easing.</summary>
    private void StartAnchor()
    {
        AnchorKey = 0;

        if (!Boxes.TryGetValue(HotKey, out var hot) || !Boxes.TryGetValue(ScrollKey, out var scroller) || scroller.ScrollY != scroller.ScrollTarget)
        {
            return;
        }

        AnchorKey = hot.Key;
        AnchorScrollKey = scroller.Key;
        AnchorY = hot.Rect.Y;
    }

    /// <summary>
    /// Scrolls so the last pressed node stays where it was on screen while content above it changes, as far as the
    /// content allows; returns whether it scrolled. Scrolling by hand ends this.
    /// </summary>
    private bool KeepAnchor()
    {
        if (AnchorKey == 0)
        {
            return false;
        }

        if (Input.WheelY != 0 || Panning || DraggedScrollbarKey != 0
            || !Boxes.TryGetValue(AnchorKey, out var anchor) || anchor.LastFrame != Frame
            || !Boxes.TryGetValue(AnchorScrollKey, out var scroller) || scroller.LastFrame != Frame
            || scroller.ScrollTarget != scroller.ScrollY)
        {
            AnchorKey = 0;
            return false;
        }

        var maxScroll = Math.Max(0, scroller.ContentHeight - scroller.Rect.Height);
        var scroll = Math.Clamp(scroller.ScrollY + anchor.Rect.Y - AnchorY, 0, maxScroll);

        if (scroll == scroller.ScrollY)
        {
            return false;
        }

        scroller.ScrollY = scroll;
        scroller.ScrollTarget = scroll;
        scroller.ScrollFrom = scroll;
        scroller.ScrollTo = scroll;
        return true;
    }

    private void UpdateScroll()
    {
        Box? preciseScrolled = null;

        // A target past the end, such as the one ScrollToEnd sets, would swallow small wheel and pan steps
        foreach (var box in BuiltThisFrame)
        {
            if ((box.Flags & BoxFlags.Scroll) != 0)
            {
                box.ScrollTarget = Math.Min(box.ScrollTarget, Math.Max(0, box.ContentHeight - box.Rect.Height));
            }
        }

        if (ScrollKey != 0 && Input.WheelY != 0 && Boxes.TryGetValue(ScrollKey, out var scrolled))
        {
            scrolled.ScrollTarget -= Input.WheelY * Px(60);
            scrolled.SnapScroll = false;

            // Fractional notches come from touchpads and smooth wheels, which already move smoothly
            if (Input.WheelY != MathF.Round(Input.WheelY))
            {
                preciseScrolled = scrolled;
            }
        }

        DragScrollbar();

        if (PanTouch() is { } panned)
        {
            preciseScrolled = panned;
        }

        foreach (var box in BuiltThisFrame)
        {
            if ((box.Flags & BoxFlags.Scroll) == 0)
            {
                continue;
            }

            var maxScroll = Math.Max(0, box.ContentHeight - box.Rect.Height);
            box.ScrollTarget = Math.Clamp(box.ScrollTarget, 0, maxScroll);
            EaseScroll(box, box == preciseScrolled || box.SnapScroll);
            box.SnapScroll = false;

            var emphasized = box.Key == ScrollbarKey || box.Key == DraggedScrollbarKey;
            box.ScrollbarHover = Approach(box.ScrollbarHover, emphasized ? 1 : 0, 18f, 0.01f);
        }
    }

    /// <summary>Thumb top and length in pixels for a scroll box with overflowing content.</summary>
    private (float Top, float Length) GetThumb(Box box)
    {
        var height = box.Rect.Height;
        var length = MathF.Max(Px(MinThumbLength), height * height / box.ContentHeight);
        var maxScroll = box.ContentHeight - height;
        var top = box.Rect.Y + ((height - length) * box.ScrollY / maxScroll);
        return (top, length);
    }

    /// <summary>Starts a thumb drag on press in a scrollbar strip, jumping to the cursor outside the thumb, and follows the cursor while held.</summary>
    private void DragScrollbar()
    {
        if (Input.MousePressed && ScrollbarKey != 0 && Boxes.TryGetValue(ScrollbarKey, out var pressed))
        {
            var (top, length) = GetThumb(pressed);
            var onThumb = Input.MouseY >= top && Input.MouseY < top + length;
            ThumbGrabOffset = onThumb ? Input.MouseY - top : length / 2;
            DraggedScrollbarKey = ScrollbarKey;
        }

        if (DraggedScrollbarKey == 0)
        {
            return;
        }

        if (!Input.MouseDown || !Boxes.TryGetValue(DraggedScrollbarKey, out var box) || box.ContentHeight <= box.Rect.Height)
        {
            DraggedScrollbarKey = 0;
            return;
        }

        var thumbLength = GetThumb(box).Length;
        var travel = box.Rect.Height - thumbLength;
        var t = Math.Clamp((Input.MouseY - ThumbGrabOffset - box.Rect.Y) / travel, 0, 1);

        // Follow the cursor directly, without the wheel's easing
        box.ScrollTarget = t * (box.ContentHeight - box.Rect.Height);
        box.ScrollY = box.ScrollTarget;
        WantsAnotherFrame = true;
    }

    /// <summary>
    /// Scrolls the box under a touch press with the finger once it moves past a slop distance, cancelling the press's
    /// click; returns the box while it pans.
    /// </summary>
    private Box? PanTouch()
    {
        // A drag a node has taken, such as a slider moved sideways, keeps the finger
        var dragTaken = DragKey != 0 && !DragAwaitsDirection;

        if (Input.MousePressed && Input.Touch && ScrollKey != 0 && ScrollbarKey == 0 && !dragTaken)
        {
            PanKey = ScrollKey;
            PanStartY = Input.MouseY;
            PanLastY = Input.MouseY;
            Panning = false;
        }

        if (PanKey == 0)
        {
            return null;
        }

        if (!Input.MouseDown || !Boxes.TryGetValue(PanKey, out var box))
        {
            PanKey = 0;
            Panning = false;
            return null;
        }

        if (!Panning && !dragTaken && MathF.Abs(Input.MouseY - PanStartY) >= Px(TouchSlop))
        {
            Panning = true;
            ActiveKey = 0;
            DragKey = 0;
        }

        if (!Panning)
        {
            return null;
        }

        box.ScrollTarget += PanLastY - Input.MouseY;
        PanLastY = Input.MouseY;
        return box;
    }

    /// <summary>Eases <see cref="Box.ScrollY"/> to its target over a fixed duration, restarting when the target moves.</summary>
    private void EaseScroll(Box box, bool immediate)
    {
        if (immediate)
        {
            box.ScrollY = box.ScrollTarget;
            box.ScrollTo = box.ScrollTarget;
            return;
        }

        if (box.ScrollTarget != box.ScrollTo)
        {
            box.ScrollFrom = box.ScrollY;
            box.ScrollTo = box.ScrollTarget;
            box.ScrollElapsed = 0;
        }

        if (box.ScrollY == box.ScrollTo)
        {
            return;
        }

        box.ScrollElapsed += DeltaTime;
        if (box.ScrollElapsed >= ScrollDuration)
        {
            box.ScrollY = box.ScrollTo;
            return;
        }

        var inverse = 1 - (box.ScrollElapsed / ScrollDuration);
        var eased = 1 - (inverse * inverse * inverse);
        box.ScrollY = box.ScrollFrom + ((box.ScrollTo - box.ScrollFrom) * eased);
        WantsAnotherFrame = true;
    }

    /// <summary>Exponential ease that snaps within <paramref name="epsilon"/> and requests frames until it settles.</summary>
    private float Approach(float current, float target, float speed, float epsilon)
    {
        if (MathF.Abs(target - current) <= epsilon)
        {
            return target;
        }

        WantsAnotherFrame = true;
        return current + (target - current) * (1f - MathF.Exp(-speed * DeltaTime));
    }

    private void Draw(Box box, DrawList list)
    {
        var r = box.Rect;

        foreach (ref readonly var command in CollectionsMarshal.AsSpan(box.Commands))
        {
            DrawCommandAt(box, command, list);
        }

        if (box.Text is { } text)
        {
            DrawAlignedText(box, box.Font!, text, box.TextColor, box.TextAlignX, box.TextAlignY, list);
        }

        if (box.Children.Count > 0)
        {
            DrawChildren(box, list);
        }

        if (FocusVisible && box.Key == FocusKey)
        {
            list.Border(r.X, r.Y, r.Width, r.Height, FocusRingColor, Px(2), Px(4));
        }
    }

    private void DrawChildren(Box box, DrawList list)
    {
        var r = box.Rect;
        var clip = (box.Flags & BoxFlags.Clip) != 0;

        if (clip)
        {
            list.PushClip(r);
        }

        foreach (var child in box.Children)
        {
            if ((child.Flags & BoxFlags.Overlay) == 0)
            {
                Draw(child, list);
            }
        }

        if ((box.Flags & BoxFlags.Scroll) != 0 && box.ContentHeight > r.Height)
        {
            DrawScrollbar(box, list);
        }

        if (clip)
        {
            list.PopClip();
        }
    }

    private void DrawScrollbar(Box box, DrawList list)
    {
        var hover = box.ScrollbarHover;
        var width = Px(ThumbWidth + ((ThumbHoverWidth - ThumbWidth) * hover));
        var (top, length) = GetThumb(box);
        var alpha = 0.28f + (0.27f * hover);

        if (box.Key == DraggedScrollbarKey)
        {
            alpha = 0.7f;
        }

        var x = box.Rect.Right - width - Px(2);
        list.Rect(x, top, width, length, Rgba.WithAlpha(0xFFFFFFFF, alpha), width / 2);
    }

    private void DrawCommandAt(Box box, in DrawCommand command, DrawList list)
    {
        var r = box.Rect;
        float x = r.X;
        float y = r.Y;
        float width = r.Width;
        float height = r.Height;

        if (!command.WholeNode)
        {
            x += Px(command.X);
            y += Px(command.Y);
            width = Px(command.Width);
            height = Px(command.Height);
        }

        switch (command.Kind)
        {
            case DrawKind.Fill:
                list.Gradient(x, y, width, height, command.Color, command.Color2, Px(command.Radius));
                break;
            case DrawKind.Stroke:
                list.Border(x, y, width, height, command.Color, Px(command.Thickness), Px(command.Radius));
                break;
            case DrawKind.Shadow:
                list.Shadow(r.X, r.Y + Px(command.Y), r.Width, r.Height, command.Color, Px(command.Thickness), Px(command.Radius));
                break;
            case DrawKind.Text:
                DrawAlignedText(box, command.Font!, command.Text!, command.Color, command.AlignX, command.AlignY, list);
                break;
            case DrawKind.Image:
                var image = command.Image;
                list.Image(r.X + ((r.Width - image.Width) / 2), r.Y + ((r.Height - image.Height) / 2), image, command.Color);
                break;
            case DrawKind.Texture when command.LiveTexture != null:
                list.Texture(r.X, r.Y, r.Width, r.Height, command.LiveTexture, command.Uv, command.Color, command.Opaque, Px(command.Radius));
                break;
            case DrawKind.Texture:
                list.Texture(r.X, r.Y, r.Width, r.Height, command.Texture, command.Uv, command.Color, command.Opaque, Px(command.Radius));
                break;
            case DrawKind.Custom:
                command.Custom!(r, list);
                break;
            case DrawKind.MaskCorners:
                list.MaskCorners(r, command.Color, Px(command.Radius));
                break;
        }
    }

    private static void DrawAlignedText(Box box, Font font, string text, uint color, float alignX, float alignY, DrawList list)
    {
        var node = box.Node;
        var left = box.Rect.X + node.LayoutPadding(PhysicalEdge.Left);
        var top = box.Rect.Y + node.LayoutPadding(PhysicalEdge.Top);
        var width = box.Rect.Width - node.LayoutPadding(PhysicalEdge.Left) - node.LayoutPadding(PhysicalEdge.Right);
        var height = box.Rect.Height - node.LayoutPadding(PhysicalEdge.Top) - node.LayoutPadding(PhysicalEdge.Bottom);
        var textWidth = Math.Min(font.Measure(text), width);

        var x = left + DrawList.Snap((width - textWidth) * alignX);
        var y = top + DrawList.Snap((height - font.LineHeight) * alignY);
        list.Text(font, text, x, y, color, width);
    }
}
