#if DEBUG
using System.Globalization;
using System.Text.Json.Nodes;
using FastUi.Automation;
using ValveResourceFormat.Renderer;
using ValveResourceFormat.Renderer.Editor.Picking;
using ValveResourceFormat.Renderer.Entities;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>What the automation tools read and change in a scene, on its render thread.</summary>
internal abstract partial class SceneView
{
    /// <summary>Runs <paramref name="work"/> on the render thread between frames and hands back its result or failure.</summary>
    protected Task<T> AutomationOnRender<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);

        Post(() =>
        {
            try
            {
                done.SetResult(work());
            }
#pragma warning disable CA1031 // The failure is handed to the caller
            catch (Exception e)
#pragma warning restore CA1031
            {
                done.SetException(e);
            }
        });

        return done.Task;
    }

    /// <summary>Runs <paramref name="work"/> on the render thread with the view's GL context, for scripts.</summary>
    public Task<T> AutomationRun<T>(Func<T> work) => AutomationOnRender(work);

    public Renderer AutomationRenderer => Renderer;

    public Scene AutomationScene => Scene;

    protected static JsonArray AutomationVector(Vector3 value) => new(MathF.Round(value.X, 2), MathF.Round(value.Y, 2), MathF.Round(value.Z, 2));

    /// <summary>A map entity as find_entities describes it, or null when the view has no entity table.</summary>
    protected virtual JsonObject? AutomationDescribeEntity(BaseEntity entity) => null;

    /// <summary>The automation id of a map entity, or null.</summary>
    protected virtual int? AutomationEntityId(EntityLump.Entity? data) => null;

    /// <summary>Moves the camera when given a position or angles, and returns where it is, between frames.</summary>
    /// <param name="angles">QAngle in degrees, pitch positive downwards.</param>
    public Task<(Vector3 Position, Vector3 Angles, int Width, int Height)> AutomationCamera(Vector3? position, Vector3? angles) => AutomationOnRender(() =>
    {
        var camera = Input!.Camera;

        if (position is { } location)
        {
            camera.SetLocation(location);
        }

        if (angles is { } qangle)
        {
            camera.SetFromQAngle(qangle);
        }

        if (position != null || angles != null)
        {
            SettleAutomationCamera();
        }

        var picker = Picker!.Texture;
        return (camera.Location, camera.GetQAngle(), picker.Width, picker.Height);
    });

    /// <summary>Moves the camera at once to frame a box, or the whole scene without one.</summary>
    public Task<JsonObject> AutomationFrame(AABB? box) => AutomationOnRender(() => FrameCamera(box ?? SceneBounds()));

    protected JsonObject FrameCamera(AABB bounds)
    {
        var camera = Input!.Camera;
        var size = bounds.Size * 1.5f;
        camera.FrameObject(bounds.Center, size.X, size.Z, size.Y);
        SettleAutomationCamera();

        return new JsonObject
        {
            ["position"] = AutomationVector(camera.Location),
            ["angles"] = AutomationVector(camera.GetQAngle()),
            ["center"] = AutomationVector(bounds.Center),
            ["size"] = AutomationVector(bounds.Size),
        };
    }

    /// <summary>Shows the camera where automation placed it, ending any glide toward another pose.</summary>
    private void SettleAutomationCamera()
    {
        // Glides run on scene time, which a paused clock would hold mid-way
        CancelCameraIntro();
        Input!.SaveCameraForTransition(transitionDuration: 0f);
        Renderer.Camera.CopyFrom(Input.Camera);
    }

    /// <summary>Drops a camera glide the view planned on opening.</summary>
    protected virtual void CancelCameraIntro()
    {
    }

    /// <summary>Draws frames until the automation clock finished its step, then settles the result.</summary>
    public async Task AutomationRunStep(CancellationToken cancellation)
    {
        while (Automation.AutomationClock.IsStepping)
        {
            await AutomationNextFrame().WaitAsync(cancellation).ConfigureAwait(false);
        }

        // GPU readbacks such as exposure arrive a frame late, so two still frames show the final state
        await AutomationNextFrame().WaitAsync(cancellation).ConfigureAwait(false);
        await AutomationNextFrame().WaitAsync(cancellation).ConfigureAwait(false);
    }

    /// <summary>Simulation time of the scene, in seconds.</summary>
    public Task<float> AutomationUptime() => AutomationOnRender(() => Renderer.Uptime);

    /// <summary>Recompiles every shader between frames; returns the compile error, or null.</summary>
    public Task<string?> AutomationReloadShaders() => AutomationOnRender(() =>
    {
        ReloadShaders(null);

        // Answered to the caller instead of the dialog
        var error = ShaderReloadError;
        ShaderReloadError = null;
        return error;
    });

    /// <summary>Describes what the next frame draws at a pixel of the render area, or the centre.</summary>
    public async Task<JsonObject> AutomationPick(int? x, int? y)
    {
        var pick = await AutomationOnRender(() =>
        {
            var texture = Picker!.Texture;
            var pixelX = x ?? texture.Width / 2;
            var pixelY = y ?? texture.Height / 2;

            if (pixelX < 0 || pixelX >= texture.Width || pixelY < 0 || pixelY >= texture.Height)
            {
                throw new ToolException(string.Create(CultureInfo.InvariantCulture, $"Pixel ({pixelX}, {pixelY}) is outside the {texture.Width}x{texture.Height} render area."));
            }

            return Picker.RequestAsync(new PickRequest(pixelX, pixelY, PickIntent.Query));
        }).ConfigureAwait(false);

        Invalidate();
        var result = await pick.ConfigureAwait(false);
        return await AutomationOnRender(() => DescribePick(result)).ConfigureAwait(false);
    }

    private JsonObject DescribePick(PickResult result)
    {
        if (Renderer.FindPickedNode(result) is not { } node)
        {
            return new JsonObject { ["hit"] = false };
        }

        var texture = Picker!.Texture;
        var reply = new JsonObject { ["hit"] = true };

        if (Unproject(node.Scene, result.Request.X / (float)texture.Width, result.Request.Y / (float)texture.Height, result.Depth) is { } position)
        {
            reply["position"] = AutomationVector(position);
            reply["distance"] = MathF.Round(Vector3.Distance(Renderer.Camera.Location, position), 2);
        }

        reply["node"] = DescribeNode(node);
        return reply;
    }

    private JsonObject DescribeNode(SceneNode node)
    {
        var bounds = node.BoundingBox.Transform(node.Scene.ToViewerWorld);
        var description = new JsonObject
        {
            ["type"] = node.GetType().Name.Replace("SceneNode", string.Empty, StringComparison.Ordinal),
            ["name"] = node.Name,
            ["layers"] = new JsonArray([.. node.Layers.Select(static layer => (JsonNode)layer.Name)]),
            ["center"] = AutomationVector(bounds.Center),
            ["size"] = AutomationVector(bounds.Size),
        };

        if (AutomationEntityId(node.EntityData) is { } id)
        {
            description["entity"] = id;
        }

        var materials = node switch
        {
            MeshCollectionNode meshes => meshes.RenderableMeshes.SelectMany(static mesh => mesh.DrawCalls).Select(static draw => draw.Material.Material.Name).Distinct().ToList(),
            SceneAggregate.Fragment fragment => [fragment.DrawCall.Material.Material.Name],
            _ => null,
        };

        if (materials != null)
        {
            description["materials"] = new JsonArray([.. materials.Select(static name => (JsonNode)name)]);
        }

        return description;
    }

    /// <summary>World position of a depth buffer sample, or null for the background.</summary>
    private Vector3? Unproject(Scene scene, float u, float v, float depth)
    {
        var inSky = scene.WorldGroup != null;
        var range = Renderer.DepthRange.Scene;
        var camera = Renderer.Camera;

        if (inSky)
        {
            range = Renderer.DepthRange.Sky;
            camera = Renderer.SkyCamera;
        }
        else if (depth > Renderer.DepthRange.Scene.Far)
        {
            range = Renderer.DepthRange.Viewmodel;
            camera = Renderer.ViewmodelCamera;
        }

        if (depth <= 0f || !Matrix4x4.Invert(camera.ViewProjectionMatrix, out var clipToWorld))
        {
            return null;
        }

        var point = Vector4.Transform(new Vector4(u * 2f - 1f, 1f - v * 2f, (depth - range.Near) / (range.Far - range.Near), 1f), clipToWorld);
        var position = point.AsVector3() / point.W;

        return inSky ? Vector3.Transform(position, scene.ToViewerWorld) : position;
    }

    /// <summary>Traces a ray or sweeps a box against what the player collides with.</summary>
    public Task<JsonObject> AutomationTrace(Vector3? from, Vector3? direction, Vector3? to, float maxDistance, Vector3? hull, bool triggers) => AutomationOnRender(() =>
    {
        var camera = Input!.Camera;
        var start = from ?? camera.Location;
        var forward = direction ?? EntityTransformHelper.EulerAnglesToForwardDirection(camera.GetQAngle());
        var end = to ?? start + MathUtils.SafeNormalize(forward) * maxDistance;
        var extents = hull.GetValueOrDefault();
        var entities = Renderer.EntitySystem;
        Rubikon.TraceResult hit;

        if (hull != null)
        {
            hit = entities.PhysicsWorld.TraceAABB(start, end, extents, Rubikon.Cs2PlayerCollisionFilter, detectStartSolid: true);
            entities.TraceAABB(start, end, extents, detectStartSolid: true, ref hit);
        }
        else
        {
            hit = entities.PhysicsWorld.TraceRay(start, end, Rubikon.Cs2PlayerCollisionFilter);
            entities.TraceRay(start, end, Rubikon.Cs2PlayerCollisionFilter, ref hit);
        }

        if (triggers)
        {
            foreach (var trigger in entities.Entities.OfType<BaseTrigger>())
            {
                if (trigger is { IsEnabled: true, IsRemoved: false, Collider: { IsEmpty: false } collider })
                {
                    var triggerHit = hull != null ? collider.TraceAABB(start, end, extents, detectStartSolid: true) : collider.TraceRay(start, end, Rubikon.Cs2PlayerCollisionFilter);
                    triggerHit.HitEntity = trigger;
                    hit.MinimizeWith(triggerHit);
                }
            }
        }

        var reply = new JsonObject { ["hit"] = hit.Hit };

        if (from == null)
        {
            reply["from"] = AutomationVector(start);
        }

        if (hit.Hit)
        {
            reply["position"] = AutomationVector(hit.HitPosition);
            reply["normal"] = AutomationVector(hit.HitNormal);
            reply["distance"] = MathF.Round(hit.Distance, 2);
        }

        if (hit.StartSolid)
        {
            reply["start_solid"] = true;
        }

        if (hit.HitEntity is { } entity)
        {
            reply["entity"] = AutomationDescribeEntity(entity) ?? new JsonObject { ["class"] = entity.GetType().Name };
        }

        return reply;
    });
}
#endif
