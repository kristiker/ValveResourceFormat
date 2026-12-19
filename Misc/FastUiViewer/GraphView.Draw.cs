using ValveResourceFormat.Graphs;

namespace FastUi;

internal abstract partial class GraphView
{
    /// <summary>Below this zoom only headers, bodies and wires are drawn.</summary>
    private const float DetailZoomCutoff = 0.2f;

    /// <summary>Below this zoom wire labels are not drawn.</summary>
    private const float WireLabelZoomCutoff = 0.4f;

    /// <summary>Horizontal run a straight wire leaves its socket on before angling away, in graph units.</summary>
    private const float StraightStub = 14;

    /// <summary>Half the width of the band around a wire that hit testing accepts, in graph units.</summary>
    private const float WireHitDistance = 5;

    private const float DashOn = 10;
    private const float DashOff = 7;

    /// <summary>Alpha of the transitive chain drawn faintly above the dimmed graph.</summary>
    private const float ChainAlpha = 150 / 255f;

    /// <summary>Multi-level dot grid, each level 5x the previous, fading in as its spacing grows.</summary>
    private static readonly float[] GridSteps = [20, 100, 500, 2500];

    private enum RenderTier
    {
        Background,
        Chain,
        Focus,
    }

    /// <summary>A wire flattened to the polyline it is drawn as, in graph units, kept until anything moves it.</summary>
    private sealed class WireShape
    {
        public readonly List<Vector2> Points = [];
        public Vector2 Min;
        public Vector2 Max;
        public float Length;
        public bool Stale = true;
    }

    private readonly Dictionary<GraphWire, WireShape> WireShapes = [];
    private GraphFonts? Fonts;

    private bool StraightWires => WireStyle == 1;

    private void InvalidateWireShapes(GraphNode node)
    {
        foreach (var socket in node.Inputs)
        {
            foreach (var wire in socket.Wires)
            {
                MarkStale(wire);
            }
        }

        foreach (var socket in node.Outputs)
        {
            foreach (var wire in socket.Wires)
            {
                MarkStale(wire);
            }
        }
    }

    private void MarkStale(GraphWire wire)
    {
        if (WireShapes.TryGetValue(wire, out var shape))
        {
            shape.Stale = true;
        }
    }

    private WireShape EnsureWireShape(GraphWire wire)
    {
        if (!WireShapes.TryGetValue(wire, out var shape))
        {
            shape = new WireShape();
            WireShapes.Add(wire, shape);
        }

        if (!shape.Stale)
        {
            return shape;
        }

        shape.Stale = false;

        var geometry = Document.Geometry;
        var route = geometry.TryRouteOf(wire);

        // A self-wire without a route gets its synthetic loop
        if (wire.From.Owner == wire.To.Owner && route is not { IsRouted: true })
        {
            Document.ReanchorWireWaypoints(wire.From.Owner);
            route = geometry.TryRouteOf(wire);
        }

        var from = geometry.PivotOf(wire.From);
        var to = geometry.PivotOf(wire.To);
        var points = shape.Points;

        if (route is not { IsRouted: true })
        {
            if (StraightWires)
            {
                points.Clear();
                points.Add(from);
                points.Add(from + new Vector2(StraightStub, 0));
                points.Add(to - new Vector2(StraightStub, 0));
                points.Add(to);
            }
            else
            {
                GraphWireCurve.Sample(from, null, to, points);
            }
        }
        else if (StraightWires || wire.From.Owner == wire.To.Owner)
        {
            // Straight mode squares off everything; otherwise only a self-loop keeps its right angles
            points.Clear();
            points.Add(from);
            points.AddRange(route.Waypoints);
            points.Add(to);
        }
        else
        {
            GraphWireCurve.Sample(from, route.Waypoints, to, points);
        }

        shape.Min = new Vector2(float.MaxValue);
        shape.Max = new Vector2(float.MinValue);
        shape.Length = 0;

        for (var i = 0; i < points.Count; i++)
        {
            shape.Min = Vector2.Min(shape.Min, points[i]);
            shape.Max = Vector2.Max(shape.Max, points[i]);

            if (i > 0)
            {
                shape.Length += Vector2.Distance(points[i - 1], points[i]);
            }
        }

        return shape;
    }

    /// <summary>Bounds of the visible nodes with a margin, or a fixed square for an empty graph.</summary>
    private (Vector2 Min, Vector2 Max) GraphBounds()
    {
        const float Padding = 200;

        Document.EnsureGeometry();

        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        var nodes = Document.Nodes;

        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];

            if (node.Hidden)
            {
                continue;
            }

            min = Vector2.Min(min, node.Position);
            max = Vector2.Max(max, node.Position + Document.Geometry.SizeOf(node));
        }

        if (min.X > max.X)
        {
            return (new Vector2(-1000), new Vector2(1000));
        }

        return (min - new Vector2(Padding), max + new Vector2(Padding));
    }

    /// <summary>
    /// What sits under a graph point: the node whose card or socket was hit, else the wire that was hit, else neither.
    /// Nodes are searched from the top of the z-order and take priority over wires.
    /// </summary>
    private (GraphNode? Node, GraphWire? Wire) HitTest(Vector2 point)
    {
        const float SocketHitRadius = GraphMetrics.SocketRadius + 3;

        var geometry = Document.Geometry;
        var nodes = Document.Nodes;

        for (var i = nodes.Count - 1; i >= 0; i--)
        {
            var node = nodes[i];

            if (node.Hidden)
            {
                continue;
            }

            var min = node.Position;
            var max = min + geometry.SizeOf(node);

            // Socket pivots sit on the card border, so the bounds grown by the socket radius reject them all at once
            if (point.X < min.X - SocketHitRadius || point.X > max.X + SocketHitRadius ||
                point.Y < min.Y - SocketHitRadius || point.Y > max.Y + SocketHitRadius)
            {
                continue;
            }

            if (point.X >= min.X && point.X <= max.X && point.Y >= min.Y && point.Y <= max.Y)
            {
                return (node, null);
            }

            if (HitsSocket(node.Inputs, point, SocketHitRadius) || HitsSocket(node.Outputs, point, SocketHitRadius))
            {
                return (node, null);
            }
        }

        var wires = Document.Wires;

        for (var i = wires.Count - 1; i >= 0; i--)
        {
            var wire = wires[i];

            if (wire.From.Owner.Hidden || wire.To.Owner.Hidden)
            {
                continue;
            }

            var shape = EnsureWireShape(wire);

            if (point.X < shape.Min.X - WireHitDistance || point.X > shape.Max.X + WireHitDistance ||
                point.Y < shape.Min.Y - WireHitDistance || point.Y > shape.Max.Y + WireHitDistance)
            {
                continue;
            }

            for (var p = 1; p < shape.Points.Count; p++)
            {
                if (DistanceToSegmentSquared(point, shape.Points[p - 1], shape.Points[p]) <= WireHitDistance * WireHitDistance)
                {
                    return (null, wire);
                }
            }
        }

        return (null, null);
    }

    private bool HitsSocket(List<GraphSocket> sockets, Vector2 point, float radius)
    {
        foreach (var socket in sockets)
        {
            var pivot = Document.Geometry.PivotOf(socket);

            if (MathF.Abs(point.X - pivot.X) <= radius && MathF.Abs(point.Y - pivot.Y) <= radius)
            {
                return true;
            }
        }

        return false;
    }

    private static float DistanceToSegmentSquared(Vector2 point, Vector2 a, Vector2 b)
    {
        var segment = b - a;
        var lengthSquared = segment.LengthSquared();
        var t = lengthSquared > 0 ? Math.Clamp(Vector2.Dot(point - a, segment) / lengthSquared, 0, 1) : 0;
        return Vector2.DistanceSquared(point, a + (segment * t));
    }

    private void Draw(RectI rect, DrawList list)
    {
        if (!Ready || Working || rect.Width <= 0 || rect.Height <= 0)
        {
            return;
        }

        Fonts ??= new GraphFonts(list.Atlas);

        if (Document.EnsureGeometry())
        {
            WireShapes.Clear();
        }

        if (NeedsFit)
        {
            NeedsFit = false;
            FitToCanvas(rect);
        }

        list.PushClip(rect);
        list.Rect(rect.X, rect.Y, rect.Width, rect.Height, GraphPalette.Canvas);

        // Graph area in view, grown so shadows and sockets at the edges still draw
        var margin = 50 / Zoom;
        var visibleMin = Origin - new Vector2(margin);
        var visibleMax = Origin + (new Vector2(rect.Width, rect.Height) / Zoom) + new Vector2(margin);

        DrawGrid(rect, list);

        DrawWires(rect, list, visibleMin, visibleMax, RenderTier.Background, 1);
        DrawNodes(rect, list, visibleMin, visibleMax, RenderTier.Background, 1);

        // With a selection or a search, dim everything so far, draw the transitive chain faintly over the dim, then the
        // focused set at full strength
        var selection = Document.Selection;

        if (!selection.IsEmpty || Document.SearchHighlight != null)
        {
            list.Rect(rect.X, rect.Y, rect.Width, rect.Height, Rgba.WithAlpha(GraphPalette.Canvas, 165 / 255f));

            if (Document.SearchHighlight == null && selection.PrimaryNode != null && selection.Connected.Count > 1)
            {
                DrawWires(rect, list, visibleMin, visibleMax, RenderTier.Chain, ChainAlpha);
                DrawNodes(rect, list, visibleMin, visibleMax, RenderTier.Chain, ChainAlpha);
            }

            DrawWires(rect, list, visibleMin, visibleMax, RenderTier.Focus, 1);
            DrawNodes(rect, list, visibleMin, visibleMax, RenderTier.Focus, 1);
        }

        list.PopClip();
    }

    private Vector2 ToScreen(RectI rect, Vector2 point) => new Vector2(rect.X, rect.Y) + ((point - Origin) * Zoom);

    private void DrawGrid(RectI rect, DrawList list)
    {
        for (var level = 0; level < GridSteps.Length; level++)
        {
            var step = GridSteps[level];
            var spacing = step * Zoom;

            if (spacing < 10)
            {
                continue;
            }

            var fade = Math.Clamp((spacing - 10) / 20, 0, 1);
            fade *= fade;

            var radius = Math.Clamp(spacing / 12, 1.2f, 2.6f);
            var color = Rgba.WithAlpha(GraphPalette.GridDot, fade * 170 / 255f);

            var startX = MathF.Floor(Origin.X / step) * step;
            var startY = MathF.Floor(Origin.Y / step) * step;
            var countX = (int)((rect.Width / Zoom) / step) + 2;
            var countY = (int)((rect.Height / Zoom) / step) + 2;

            if (countX * countY > 40000)
            {
                continue;
            }

            for (var ix = 0; ix < countX; ix++)
            {
                for (var iy = 0; iy < countY; iy++)
                {
                    var dot = ToScreen(rect, new Vector2(startX + (ix * step), startY + (iy * step)));
                    list.Rect(dot.X - radius, dot.Y - radius, radius * 2, radius * 2, color, radius);
                }
            }
        }
    }

    private RenderTier WireTier(GraphWire wire)
    {
        var selection = Document.Selection;

        if (Document.SearchHighlight != null)
        {
            return Document.MatchesSearchHighlight(wire.From.Owner) && Document.MatchesSearchHighlight(wire.To.Owner)
                ? RenderTier.Focus
                : RenderTier.Background;
        }

        if (wire == selection.Wire ||
            (selection.PrimaryNode != null && (wire.From.Owner == selection.PrimaryNode || wire.To.Owner == selection.PrimaryNode)))
        {
            return RenderTier.Focus;
        }

        if (selection.PrimaryNode != null && selection.Connected.Contains(wire.From.Owner) && selection.Connected.Contains(wire.To.Owner))
        {
            return RenderTier.Chain;
        }

        return RenderTier.Background;
    }

    private RenderTier NodeTier(GraphNode node)
    {
        var selection = Document.Selection;

        if (Document.SearchHighlight != null)
        {
            return Document.MatchesSearchHighlight(node) ? RenderTier.Focus : RenderTier.Background;
        }

        if (node == selection.PrimaryNode ||
            (selection.PrimaryNode != null && (selection.DirectIn.Contains(node) || selection.DirectOut.Contains(node))) ||
            (selection.Wire != null && (selection.Wire.From.Owner == node || selection.Wire.To.Owner == node)))
        {
            return RenderTier.Focus;
        }

        if (selection.PrimaryNode != null && selection.Connected.Contains(node))
        {
            return RenderTier.Chain;
        }

        return RenderTier.Background;
    }

    private void DrawWires(RectI rect, DrawList list, Vector2 visibleMin, Vector2 visibleMax, RenderTier tier, float alpha)
    {
        var wires = Document.Wires;

        for (var i = 0; i < wires.Count; i++)
        {
            var wire = wires[i];

            if (wire.From.Owner.Hidden || wire.To.Owner.Hidden || WireTier(wire) != tier)
            {
                continue;
            }

            var shape = EnsureWireShape(wire);

            if (shape.Max.X < visibleMin.X || shape.Min.X > visibleMax.X || shape.Max.Y < visibleMin.Y || shape.Min.Y > visibleMax.Y)
            {
                continue;
            }

            DrawWire(rect, list, wire, shape, alpha);
        }
    }

    private void DrawWire(RectI rect, DrawList list, GraphWire wire, WireShape shape, float alpha)
    {
        var points = shape.Points;
        var from = points[0];
        var to = points[^1];

        if (Vector2.Distance(from, to) < 1)
        {
            return;
        }

        var selection = Document.Selection;
        var width = GraphMetrics.WireWidth * MathF.Max(1, 1 / Zoom);

        if (wire == HoveredWire || wire == selection.Wire)
        {
            width *= 1.8f;
        }

        var underlay = Rgba.WithAlpha(GraphPalette.WireUnderlay, alpha);
        var underlayWidth = (width + 1.6f) * Zoom;

        for (var i = 1; i < points.Count; i++)
        {
            var a = ToScreen(rect, points[i - 1]);
            var b = ToScreen(rect, points[i]);
            list.Line(a.X, a.Y, b.X, b.Y, underlay, underlay, underlayWidth);
        }

        var touchesSelection = wire == selection.Wire ||
            (selection.PrimaryNode != null && (wire.From.Owner == selection.PrimaryNode || wire.To.Owner == selection.PrimaryNode));

        uint fromColor;
        uint toColor;

        if (touchesSelection)
        {
            fromColor = GraphPalette.Selection;
            toColor = fromColor;
        }
        else
        {
            fromColor = GraphPalette.Signal(wire.From.Hue);
            toColor = GraphPalette.Signal(wire.To.Hue);
        }

        fromColor = Rgba.WithAlpha(fromColor, alpha);
        toColor = Rgba.WithAlpha(toColor, alpha);

        // The gradient runs along the line between the end points, not along the curve
        var axis = to - from;
        var axisScale = 1 / axis.LengthSquared();
        var screenWidth = width * Zoom;
        var walked = 0f;

        for (var i = 1; i < points.Count; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            var segmentLength = Vector2.Distance(a, b);

            if (!wire.Dashed)
            {
                DrawWireSegment(rect, list, a, b, from, axis, axisScale, fromColor, toColor, screenWidth);
                continue;
            }

            // Cut the segment into the dash pattern measured from the start of the wire
            var start = 0f;

            while (start < segmentLength)
            {
                var phase = (walked + start) % (DashOn + DashOff);
                var remaining = phase < DashOn ? DashOn - phase : DashOn + DashOff - phase;
                var end = MathF.Min(segmentLength, start + remaining);

                if (phase < DashOn)
                {
                    var direction = (b - a) / segmentLength;
                    DrawWireSegment(rect, list, a + (direction * start), a + (direction * end), from, axis, axisScale, fromColor, toColor, screenWidth, roundCaps: false);
                }

                start = end;
            }

            walked += segmentLength;
        }

        if (wire.Label != null && Zoom >= WireLabelZoomCutoff)
        {
            DrawWireLabel(rect, list, wire.Label, shape, alpha);
        }
    }

    private void DrawWireSegment(RectI rect, DrawList list, Vector2 a, Vector2 b, Vector2 from, Vector2 axis, float axisScale, uint fromColor, uint toColor, float width, bool roundCaps = true)
    {
        var colorA = fromColor;
        var colorB = toColor;

        if (fromColor != toColor)
        {
            colorA = GraphPalette.Blend(fromColor, toColor, Math.Clamp(Vector2.Dot(a - from, axis) * axisScale, 0, 1));
            colorB = GraphPalette.Blend(fromColor, toColor, Math.Clamp(Vector2.Dot(b - from, axis) * axisScale, 0, 1));
        }

        var screenA = ToScreen(rect, a);
        var screenB = ToScreen(rect, b);
        list.Line(screenA.X, screenA.Y, screenB.X, screenB.Y, colorA, colorB, width, roundCaps);
    }

    /// <summary>
    /// Draws the label a quarter of the way along the wire, where wires sharing a socket have spread apart and wires
    /// running both ways between two nodes have not crossed yet.
    /// </summary>
    private void DrawWireLabel(RectI rect, DrawList list, string label, WireShape shape, float alpha)
    {
        var font = Fonts!.Small(Zoom);

        if (font == null)
        {
            return;
        }

        var points = shape.Points;
        var target = shape.Length / 4;
        var center = points[0];

        for (var i = 1; i < points.Count; i++)
        {
            var segmentLength = Vector2.Distance(points[i - 1], points[i]);

            if (segmentLength >= target)
            {
                center = Vector2.Lerp(points[i - 1], points[i], segmentLength > 0 ? target / segmentLength : 0);
                break;
            }

            target -= segmentLength;
        }

        var screen = ToScreen(rect, center);
        var textWidth = font.Measure(label);
        var padX = 4 * Zoom;
        var padY = 2 * Zoom;

        list.Rect(screen.X - (textWidth / 2) - padX, screen.Y - (font.LineHeight / 2) - padY, textWidth + (padX * 2), font.LineHeight + (padY * 2),
            Rgba.WithAlpha(GraphPalette.Canvas, 215 / 255f * alpha), 4 * Zoom);
        list.Text(font, label, screen.X - (textWidth / 2), screen.Y - (font.LineHeight / 2), Rgba.WithAlpha(GraphPalette.TextDim, alpha));
    }

    private void DrawNodes(RectI rect, DrawList list, Vector2 visibleMin, Vector2 visibleMax, RenderTier tier, float alpha)
    {
        // A running search replaces the selection colouring
        var searching = Document.SearchHighlight != null;
        var selection = Document.Selection;
        var nodes = Document.Nodes;

        for (var i = 0; i < nodes.Count; i++)
        {
            var node = nodes[i];

            if (node.Hidden || NodeTier(node) != tier)
            {
                continue;
            }

            var size = Document.Geometry.SizeOf(node);

            if (node.Position.X + size.X + 14 < visibleMin.X || node.Position.X - 14 > visibleMax.X ||
                node.Position.Y + size.Y + 14 < visibleMin.Y || node.Position.Y - 14 > visibleMax.Y)
            {
                continue;
            }

            var isPrimary = !searching && node == selection.PrimaryNode;
            uint? connectedColor = null;

            if (!searching && !isPrimary && tier == RenderTier.Focus)
            {
                if (selection.PrimaryNode != null)
                {
                    // Upstream neighbours in the input colour, downstream in the output colour, both ways in accent
                    var isIn = selection.DirectIn.Contains(node);
                    var isOut = selection.DirectOut.Contains(node);

                    if (isIn == isOut)
                    {
                        connectedColor = GraphPalette.SelectionSoft;
                    }
                    else if (isIn)
                    {
                        connectedColor = GraphPalette.Signal(GraphHue.Cyan);
                    }
                    else
                    {
                        connectedColor = GraphPalette.Signal(GraphHue.Orange);
                    }
                }
                else
                {
                    connectedColor = GraphPalette.SelectionSoft;
                }
            }

            var isHovered = !isPrimary && connectedColor == null && node == HoveredNode;
            DrawNode(rect, list, node, isPrimary, connectedColor, isHovered, alpha);
        }
    }

    private void DrawNode(RectI rect, DrawList list, GraphNode node, bool isPrimary, uint? connectedColor, bool isHovered, float alpha)
    {
        var fonts = Fonts!;
        var topLeft = ToScreen(rect, node.Position);
        var x = topLeft.X;
        var y = topLeft.Y;
        var size = Document.Geometry.SizeOf(node) * Zoom;
        var radius = GraphMetrics.CornerRadius * Zoom;
        var headerHeight = GraphMetrics.HeaderHeight * Zoom;
        var details = Zoom >= DetailZoomCutoff;

        if (details)
        {
            if (isPrimary)
            {
                list.Shadow(x, y, size.X, size.Y, Rgba.WithAlpha(GraphPalette.SelectedShadow, alpha), 12 * Zoom, radius);
            }
            else if (connectedColor != null)
            {
                list.Shadow(x, y, size.X, size.Y, Rgba.WithAlpha(GraphPalette.ConnectedShadow, alpha), 10 * Zoom, radius);
            }
            else
            {
                list.Shadow(x, y + (2 * Zoom), size.X, size.Y, Rgba.WithAlpha(GraphPalette.Shadow, alpha), 8 * Zoom, radius);
            }
        }

        var body = node.BodyTint is { } tint ? GraphPalette.BodyTint(tint) : GraphPalette.NodeBody;
        list.Rect(x, y, size.X, size.Y, Rgba.WithAlpha(body, alpha), radius);

        // Header with only its top corners rounded: a rounded band, squared off below the rounding
        var header = Rgba.WithAlpha(GraphPalette.Category(node.EffectiveCategory), alpha);
        list.Rect(x, y, size.X, headerHeight, header, radius);
        list.Rect(x, y + radius, size.X, headerHeight - radius, header);

        var titleOffset = 0f;

        if (node.IconKey != null)
        {
            titleOffset = headerHeight;
            var iconSize = (int)MathF.Round(22 * Zoom);

            if (details && iconSize >= GraphFonts.MinPixelSize && TryGetIcon(list.Atlas, node.IconKey, iconSize, out var icon))
            {
                list.Image(x + (4 * Zoom), y + (2 * Zoom), icon, Rgba.WithAlpha(0xFFFFFFFF, alpha));
            }
        }

        uint outline;
        float thickness;

        if (isPrimary)
        {
            (outline, thickness) = (GraphPalette.Selection, 2f);
        }
        else if (connectedColor is { } connected)
        {
            (outline, thickness) = (connected, 1.6f);
        }
        else if (isHovered)
        {
            (outline, thickness) = (GraphPalette.Hover, 1.4f);
        }
        else
        {
            (outline, thickness) = (GraphPalette.NodeOutline, 1f);
        }

        // The stroke straddles the card edge
        thickness *= Zoom;
        list.Border(x - (thickness / 2), y - (thickness / 2), size.X + thickness, size.Y + thickness, Rgba.WithAlpha(outline, alpha), thickness, radius + (thickness / 2));

        var margin = GraphMetrics.MarginX * Zoom;
        var headerCenter = y + (headerHeight / 2);
        var titleRight = x + size.X - margin;

        if (!string.IsNullOrEmpty(node.Subtitle) && fonts.Small(Zoom) is { } subtitleFont)
        {
            var subtitleWidth = subtitleFont.Measure(node.Subtitle);
            titleRight -= subtitleWidth + (14 * Zoom);
            list.Text(subtitleFont, node.Subtitle, x + size.X - margin - subtitleWidth, headerCenter - (subtitleFont.LineHeight / 2), Rgba.WithAlpha(GraphPalette.HeaderTextDim, alpha));
        }

        if (fonts.Title(Zoom) is { } titleFont)
        {
            var titleX = x + titleOffset + margin;
            list.Text(titleFont, node.Title, titleX, headerCenter - (titleFont.LineHeight / 2), Rgba.WithAlpha(GraphPalette.HeaderText, alpha), MathF.Max(0, titleRight - titleX));
        }

        if (!details)
        {
            return;
        }

        var geometry = Document.Geometry.NodeOf(node);
        var left = x;
        var right = x + size.X;

        for (var i = 0; i < geometry.LayoutRows.Count; i++)
        {
            var rowCenter = y + (geometry.RowCenters[i] * Zoom);

            switch (geometry.LayoutRows[i])
            {
                case TextRow textRow:
                    DrawTextRow(list, textRow, left, right, rowCenter, alpha);
                    break;

                case SocketRow socketRow:
                    DrawSocket(list, socketRow.Socket, left, right, rowCenter, alpha);
                    break;

                case PairedSocketRow pairedRow:
                    if (pairedRow.Input != null)
                    {
                        DrawSocket(list, pairedRow.Input, left, right, rowCenter, alpha);
                    }

                    if (pairedRow.Output != null)
                    {
                        DrawSocket(list, pairedRow.Output, left, right, rowCenter, alpha);
                    }

                    break;

                case ResourceRow resourceRow:
                    DrawResourceRow(list, resourceRow, left, right, rowCenter, alpha);
                    break;

                case AnnotationRow annotationRow:
                    DrawAnnotationRow(list, annotationRow, left, right, rowCenter, alpha);
                    break;
            }
        }
    }

    /// <summary>Draws an icon 14 units square with its left edge at <paramref name="x"/>, centered on a row.</summary>
    private static void DrawRowIcon(DrawList list, in AtlasImage icon, float x, float rowCenter, float alpha)
        => list.Image(x, rowCenter - (icon.Height / 2f), icon, Rgba.WithAlpha(0xFFFFFFFF, alpha));

    private int RowIconSize => (int)MathF.Round(14 * Zoom);

    private void DrawTextRow(DrawList list, TextRow row, float left, float right, float rowCenter, float alpha)
    {
        if (row.Text.Length == 0 && !row.IsMessage)
        {
            return;
        }

        var x = left + (GraphMetrics.MarginX * Zoom);
        var color = GraphPalette.Text;
        var font = Fonts!.Row(Zoom);

        if (row.IsMessage)
        {
            if (RowIconSize >= GraphFonts.MinPixelSize)
            {
                DrawRowIcon(list, Sidebar.Icons.Get("About", RowIconSize), x, rowCenter, alpha);
            }

            x += 19 * Zoom;
            color = GraphPalette.MessageText;
            font = Fonts.Message(Zoom);
        }

        if (font != null)
        {
            list.Text(font, row.Text, x, rowCenter - (font.LineHeight / 2), Rgba.WithAlpha(color, alpha), MathF.Max(0, right - x));
        }
    }

    private void DrawResourceRow(DrawList list, ResourceRow row, float left, float right, float rowCenter, float alpha)
    {
        var x = left + (GraphMetrics.MarginX * Zoom);

        if (RowIconSize >= GraphFonts.MinPixelSize)
        {
            DrawRowIcon(list, Sidebar.Icons.ForExtension(row.Icon, RowIconSize), x, rowCenter, alpha);
        }

        x += 19 * Zoom;

        if (Fonts!.Row(Zoom) is { } font)
        {
            list.Text(font, row.Text, x, rowCenter - (font.LineHeight / 2), Rgba.WithAlpha(GraphPalette.Signal(row.Hue), alpha), MathF.Max(0, right - x));
        }
    }

    private void DrawAnnotationRow(DrawList list, AnnotationRow row, float left, float right, float rowCenter, float alpha)
    {
        var color = Rgba.WithAlpha(GraphPalette.Signal(row.Hue), alpha);
        var markerX = left + ((GraphMetrics.MarginX + 4) * Zoom);

        // A diamond 8 units across: a square segment along the diagonal, as wide as it is long
        var half = 2 * Zoom;
        list.Line(markerX - half, rowCenter - half, markerX + half, rowCenter + half, color, color, 4 * MathF.Sqrt(2) * Zoom, roundCaps: false);

        if (Fonts!.Row(Zoom) is { } font)
        {
            var x = left + ((GraphMetrics.MarginX + 14) * Zoom);
            list.Text(font, row.Text, x, rowCenter - (font.LineHeight / 2), color, MathF.Max(0, right - x));
        }
    }

    private void DrawSocket(DrawList list, GraphSocket socket, float left, float right, float rowCenter, float alpha)
    {
        var pivotX = socket.IsInput ? left : right;
        var color = Rgba.WithAlpha(GraphPalette.Signal(socket.Hue), alpha);
        var outline = Rgba.WithAlpha(GraphPalette.SocketOutline, alpha);
        var radius = GraphMetrics.SocketRadius * Zoom;

        if (socket.IsInput && socket.Wires.Count > 1)
        {
            // Inputs that receive several wires draw as a taller capsule
            var halfWidth = 4.5f * Zoom;
            var halfHeight = 8 * Zoom;
            list.Rect(pivotX - halfWidth, rowCenter - halfHeight, halfWidth * 2, halfHeight * 2, color, halfWidth);
            list.Border(pivotX - halfWidth - (Zoom / 2), rowCenter - halfHeight - (Zoom / 2), (halfWidth * 2) + Zoom, (halfHeight * 2) + Zoom, outline, Zoom, halfWidth + (Zoom / 2));
        }
        else if (socket.IsConnected)
        {
            list.Rect(pivotX - radius, rowCenter - radius, radius * 2, radius * 2, color, radius);
            var outer = radius + (Zoom / 2);
            list.Border(pivotX - outer, rowCenter - outer, outer * 2, outer * 2, outline, Zoom, outer);
        }
        else
        {
            list.Border(pivotX - radius, rowCenter - radius, radius * 2, radius * 2, color, 1.8f * Zoom, radius);
        }

        if (socket.Name.Length == 0 || Fonts!.Row(Zoom) is not { } font)
        {
            return;
        }

        var margin = GraphMetrics.MarginX * Zoom;
        var top = rowCenter - (font.LineHeight / 2);
        var textColor = Rgba.WithAlpha(GraphPalette.Text, alpha);

        if (socket.IsInput)
        {
            list.Text(font, socket.Name, left + margin, top, textColor);
        }
        else
        {
            list.Text(font, socket.Name, right - margin - font.Measure(socket.Name), top, textColor);
        }
    }
}
