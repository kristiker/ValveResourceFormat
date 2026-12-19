namespace FastUi;

/// <summary>
/// An external texture whose image changes while the UI around it does not, such as a view rendered on another
/// thread. The host takes finished images between frames and presents them over the last built UI without building
/// it again.
/// </summary>
internal abstract class LiveTexture
{
    /// <summary>GL name of the texture to draw, 0 before the first image.</summary>
    public uint Handle { get; protected set; }

    /// <summary>Switches to a finished image, on the UI thread with its GL context current. Returns whether it did.</summary>
    public abstract bool TakeImage();
}
