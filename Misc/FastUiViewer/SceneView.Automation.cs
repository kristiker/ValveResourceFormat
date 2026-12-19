#if DEBUG
namespace FastUi;

/// <summary>What the automation tools read and change in a scene, on its render thread.</summary>
internal abstract partial class SceneView
{
    /// <summary>Moves the camera when given a position or angles, and returns where it is, between frames.</summary>
    /// <param name="angles">QAngle in degrees, pitch positive downwards.</param>
    public Task<(Vector3 Position, Vector3 Angles)> AutomationCamera(Vector3? position, Vector3? angles)
    {
        var done = new TaskCompletionSource<(Vector3, Vector3)>(TaskCreationOptions.RunContinuationsAsynchronously);

        Post(() =>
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
                Renderer.Camera.CopyFrom(camera);
            }

            done.SetResult((camera.Location, camera.GetQAngle()));
        });

        return done.Task;
    }

    /// <summary>Recompiles every shader between frames; returns the compile error, or null.</summary>
    public Task<string?> AutomationReloadShaders()
    {
        var done = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);

        Post(() =>
        {
            ReloadShaders(null);

            // Answered to the caller instead of the dialog
            var error = ShaderReloadError;
            ShaderReloadError = null;
            done.SetResult(error);
        });

        return done.Task;
    }
}
#endif
