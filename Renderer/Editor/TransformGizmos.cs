using ValveResourceFormat.Graphs;
using ValveResourceFormat.Renderer.Editor.ToolRender;

namespace ValveResourceFormat.Renderer.Editor;

/// <summary>
/// Draggable world space move and rotate handles, drawn as lines on top of the scene.
/// </summary>
internal sealed class TransformGizmos
{
    public sealed class Gizmo(string name, bool allowRotation)
    {
        public string Name { get; } = name;
        public bool AllowRotation { get; } = allowRotation;
        public bool Visible { get; set; }
        public bool HasValue { get; set; }
        public Vector3 Position { get; set; }
        public Quaternion Rotation { get; set; } = Quaternion.Identity;
    }

    // Handles 0 to 2 move along an axis, 3 moves in the screen plane, and 4 to 6 rotate around an axis
    private const int NoHandle = -1;
    private const int MoveScreen = 3;
    private const int Rotate = 4;

    private const float SizeInPixels = 90f;
    private const float PickDistanceInPixels = 7f;
    private const int RingSegments = 48;
    private const float RingRadius = 0.7f;

    private static readonly Vector3[] Axes = [Vector3.UnitX, Vector3.UnitY, Vector3.UnitZ];
    private static readonly Color32[] AxisColors = [new(0.9f, 0.25f, 0.25f, 1f), new(0.3f, 0.85f, 0.3f, 1f), new(0.3f, 0.5f, 1f, 1f)];

    public List<Gizmo> Gizmos { get; } = [];
    public Gizmo? HoveredGizmo { get; private set; }
    public Gizmo? ActiveGizmo { get; private set; }

    // Lines of one gizmo at a time, reused so hovering and drawing allocate nothing
    private readonly List<(int Handle, Vector3 From, Vector3 To)> Lines = [];

    private int HoveredHandle = NoHandle;
    private int ActiveHandle = NoHandle;
    private (Vector3 Position, Quaternion Rotation, Vector3 Hit, Vector2 Mouse) DragStart;

    public void UpdateHover(Camera camera, Vector2 mouse)
    {
        HoveredGizmo = null;
        HoveredHandle = NoHandle;

        var bestDistance = PickDistanceInPixels;

        foreach (var gizmo in Gizmos)
        {
            foreach (var (handle, from, to) in CollectLines(camera, gizmo))
            {
                // The centre square gets a head start, so a move along all axes stays reachable where they meet
                var distance = DistanceToLine(camera, mouse, from, to) - (handle == MoveScreen ? PickDistanceInPixels : 0f);
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    HoveredGizmo = gizmo;
                    HoveredHandle = handle;
                }
            }
        }
    }

    public bool BeginDrag(Camera camera, Vector2 mouse)
    {
        if (HoveredGizmo == null)
        {
            return false;
        }

        ActiveGizmo = HoveredGizmo;
        ActiveHandle = HoveredHandle;
        DragStart = (ActiveGizmo.Position, ActiveGizmo.Rotation, ActiveGizmo.Position, mouse);
        DragStart.Hit = DragPoint(camera, mouse) ?? ActiveGizmo.Position;
        return true;
    }

    public void Drag(Camera camera, Vector2 mouse)
    {
        if (ActiveGizmo == null)
        {
            return;
        }

        var point = DragPoint(camera, mouse);

        if (ActiveHandle <= MoveScreen)
        {
            if (point is { } hit)
            {
                ActiveGizmo.Position = DragStart.Position + (hit - DragStart.Hit);
            }

            return;
        }

        var axis = Axes[ActiveHandle - Rotate];

        // A ring seen edge on has no usable plane, so the horizontal mouse travel turns it instead
        var angle = (mouse.X - DragStart.Mouse.X) * 0.01f;

        if (point is { } ringHit && MathF.Abs(Vector3.Dot(axis, camera.ScreenPointToDirection(mouse))) >= 0.1f)
        {
            var from = DragStart.Hit - DragStart.Position;
            var to = ringHit - DragStart.Position;
            angle = MathF.Atan2(Vector3.Dot(axis, Vector3.Cross(from, to)), Vector3.Dot(from, to));
        }

        ActiveGizmo.Rotation = Quaternion.Normalize(Quaternion.Concatenate(DragStart.Rotation, Quaternion.CreateFromAxisAngle(axis, angle)));
    }

    public void EndDrag()
    {
        ActiveGizmo = null;
        ActiveHandle = NoHandle;
    }

    public void Draw(ToolRenderContext context, Camera camera)
    {
        var (highlighted, highlightedHandle) = ActiveGizmo != null ? (ActiveGizmo, ActiveHandle) : (HoveredGizmo, HoveredHandle);

        context.PushRenderMode(ToolRenderMode.WireframeNoZ);

        foreach (var gizmo in Gizmos)
        {
            foreach (var (handle, from, to) in CollectLines(camera, gizmo))
            {
                Color32 color;

                if (gizmo == highlighted && handle == highlightedHandle)
                {
                    color = Color32.Yellow;
                }
                else if (handle == MoveScreen)
                {
                    color = Color32.White;
                }
                else
                {
                    color = AxisColors[handle % Rotate];
                }

                context.DrawLine(from, to, color);
            }
        }

        context.PopRenderMode();
    }

    // The lines a gizmo is drawn with and picked by, each with the handle it belongs to
    private List<(int Handle, Vector3 From, Vector3 To)> CollectLines(Camera camera, Gizmo gizmo)
    {
        Lines.Clear();

        var center = gizmo.Position;
        var depth = Vector3.Dot(center - camera.Location, camera.Forward);

        if (!gizmo.Visible || !gizmo.HasValue || depth <= 0f || camera.WindowSize.Y <= 0f)
        {
            return Lines;
        }

        // World units covering a fixed number of pixels here, so the handles keep their screen size
        var size = SizeInPixels * 2f * depth / (camera.ProjectionMatrix.M22 * camera.WindowSize.Y);

        for (var axis = 0; axis < 3; axis++)
        {
            Lines.Add((axis, center, center + (Axes[axis] * size)));

            if (!gizmo.AllowRotation)
            {
                continue;
            }

            var u = Axes[(axis + 1) % 3] * size * RingRadius;
            var v = Axes[(axis + 2) % 3] * size * RingRadius;
            var previous = center + u;

            for (var i = 1; i <= RingSegments; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / RingSegments);
                var point = center + (u * cos) + (v * sin);
                Lines.Add((Rotate + axis, previous, point));
                previous = point;
            }
        }

        var right = camera.Right * size * 0.06f;
        var up = camera.Up * size * 0.06f;
        Lines.Add((MoveScreen, center - right - up, center + right - up));
        Lines.Add((MoveScreen, center + right - up, center + right + up));
        Lines.Add((MoveScreen, center + right + up, center - right + up));
        Lines.Add((MoveScreen, center - right + up, center - right - up));
        return Lines;
    }

    // Point under the cursor on the active handle's axis, on the screen plane or on the plane of its ring
    private Vector3? DragPoint(Camera camera, Vector2 mouse)
    {
        var origin = camera.Location;
        var direction = camera.ScreenPointToDirection(mouse);
        var start = DragStart.Position;

        if (ActiveHandle < MoveScreen)
        {
            var axis = Axes[ActiveHandle];
            var along = Vector3.Dot(axis, direction);
            var denominator = 1f - (along * along);

            if (denominator < 1e-4f)
            {
                return null;
            }

            var toStart = start - origin;
            return start + (axis * (((along * Vector3.Dot(direction, toStart)) - Vector3.Dot(axis, toStart)) / denominator));
        }

        var normal = ActiveHandle == MoveScreen ? camera.Forward : Axes[ActiveHandle - Rotate];
        var facing = Vector3.Dot(normal, direction);
        var distance = MathF.Abs(facing) < 1e-5f ? -1f : Vector3.Dot(normal, start - origin) / facing;
        return distance < 0f ? null : origin + (direction * distance);
    }

    private static float DistanceToLine(Camera camera, Vector2 mouse, Vector3 from, Vector3 to)
    {
        if (camera.WorldToScreenPoint(from) is not { } start || camera.WorldToScreenPoint(to) is not { } end)
        {
            return float.MaxValue;
        }

        return GraphSegmentGeometry.DistanceToSegment(mouse, start, end);
    }
}
