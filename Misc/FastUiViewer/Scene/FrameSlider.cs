using System.Globalization;

namespace FastUi;

/// <summary>Sidebar slider over the frames of an animation cycle, labeled with the frame and the frame count.</summary>
internal sealed class FrameSlider
{
    private string[] Texts = [];
    private float Position;

    /// <summary>Builds the slider; returns true with the frame to seek to when it was dragged.</summary>
    public bool Build(Ui ui, int cycleFrames, int currentFrame, out int target)
    {
        if (Texts.Length != cycleFrames + 1)
        {
            Texts = new string[cycleFrames + 1];

            for (var i = 0; i <= cycleFrames; i++)
            {
                Texts[i] = string.Create(CultureInfo.InvariantCulture, $"{i} / {cycleFrames}");
            }
        }

        var frame = Math.Clamp(currentFrame, 0, cycleFrames);
        Position = (float)frame / cycleFrames;

        if (!Sidebar.SliderContinuous(ui, "Animation Frame", Texts[frame], ref Position))
        {
            target = frame;
            return false;
        }

        target = (int)MathF.Round(Position * cycleFrames);
        return true;
    }
}
