using System.Diagnostics;
using System.Globalization;
using ValveResourceFormat.ResourceTypes;
using ValveResourceFormat.Utils;

namespace FastUi;

/// <summary>Source 2 Viewer's sprite sheet controls: a sequence, how the sheet is shown, and playback of its frames.</summary>
internal sealed partial class TextureView
{
    private const float SpriteRateMax = 4;
    private const float SpriteFpsMax = 60;

    private static readonly string[] SpriteDisplayNames = ["Full sheet", "Outline current frame", "Crop to current frame"];

    private enum SpriteSheetDisplay
    {
        FullSheet,
        OutlineFrame,
        CropToFrame,
    }

    private Texture.SpritesheetData? SpriteSheet;
    private string[] SequenceNames = [];

    // Sidebar state on the UI thread
    private int Sequence;
    private bool SequenceOpen;
    private int SpriteDisplay = (int)SpriteSheetDisplay.OutlineFrame;
    private bool SpriteDisplayOpen;
    private bool SpritePlaying = true;
    private bool SpriteLoop = true;
    private bool SpriteInFps;
    private float SpriteRate = 1 / SpriteRateMax;
    private float SpriteCycle;
    private int SpriteFrame;
    private string SpriteFrameText = string.Empty;
    private float SpriteFrameSlider;
    private long LastSpriteTick;

    // Render thread copies
    private SpriteSheetDisplay RenderSpriteDisplay;
    private Vector4 RenderFrameRect = new(0, 0, 1, 1);
    private Vector4 RenderCroppedRect = new(0, 0, 1, 1);

    private void LoadSpriteSheet(Texture data)
    {
        SpriteSheet = data.GetSpriteSheetData();

        if (SpriteSheet == null || SpriteSheet.Sequences.Length == 0)
        {
            SpriteSheet = null;
            return;
        }

        SequenceNames = [.. SpriteSheet.Sequences.Select(SequenceName)];
        SetSpriteFrame(0);
    }

    /// <summary>The id and frame count of a sequence, with its name between when that is more than a number.</summary>
    private static string SequenceName(Texture.SpritesheetData.Sequence sequence)
    {
        var frames = sequence.Frames.Length == 1 ? "frame" : "frames";

        if (sequence.IsNamed && !uint.TryParse(sequence.Name, CultureInfo.InvariantCulture, out _))
        {
            return string.Create(CultureInfo.InvariantCulture, $"#{sequence.Id} {sequence.Name} ({sequence.Frames.Length} {frames})");
        }

        return string.Create(CultureInfo.InvariantCulture, $"#{sequence.Id} ({sequence.Frames.Length} {frames})");
    }

    private float SpriteAnimationRate => SpriteRate * (SpriteInFps ? SpriteFpsMax : SpriteRateMax);

    private void SetSpriteFrame(int frame)
    {
        SpriteFrame = frame;
        var sequence = SpriteSheet!.Sequences[Sequence];
        var unit = SpriteInFps ? "frames/s" : "passes/s";
        SpriteFrameText = string.Create(CultureInfo.InvariantCulture, $"Frame: {frame + 1} / {sequence.Frames.Length}    Rate: {SpriteAnimationRate:0.##} {unit}");
        SpriteFrameSlider = sequence.Frames.Length > 1 ? (float)frame / (sequence.Frames.Length - 1) : 0;
        Invalidate();
    }

    /// <summary>Size factor of the shown part of the sheet, the current frame's rect when cropping to it.</summary>
    private Vector2 SpriteCropScale
    {
        get
        {
            if (SpriteDisplay != (int)SpriteSheetDisplay.CropToFrame || !TryGetFrameRects(out var frame, out _))
            {
                return Vector2.One;
            }

            return new Vector2(frame.Z - frame.X, frame.W - frame.Y);
        }
    }

    private bool TryGetFrameRects(out Vector4 frameRect, out Vector4 croppedRect)
    {
        frameRect = new Vector4(0, 0, 1, 1);
        croppedRect = frameRect;

        if (SpriteSheet == null)
        {
            return false;
        }

        var frames = SpriteSheet.Sequences[Sequence].Frames;

        if (frames.Length == 0 || frames[Math.Clamp(SpriteFrame, 0, frames.Length - 1)].Images is not [var image, ..])
        {
            return false;
        }

        frameRect = new Vector4(image.UncroppedMin.X, image.UncroppedMin.Y, image.UncroppedMax.X, image.UncroppedMax.Y);
        croppedRect = new Vector4(image.CroppedMin.X, image.CroppedMin.Y, image.CroppedMax.X, image.CroppedMax.Y);
        return true;
    }

    private void SnapshotSprites()
    {
        RenderSpriteDisplay = SpriteSheetDisplay.FullSheet;

        if (TryGetFrameRects(out RenderFrameRect, out RenderCroppedRect))
        {
            RenderSpriteDisplay = (SpriteSheetDisplay)SpriteDisplay;
        }
    }

    private void AdvanceSprites(Ui ui)
    {
        var now = Stopwatch.GetTimestamp();
        var deltaTime = LastSpriteTick == 0 ? 0 : (float)Stopwatch.GetElapsedTime(LastSpriteTick, now).TotalSeconds;
        LastSpriteTick = now;

        if (SpriteSheet == null || !SpritePlaying)
        {
            LastSpriteTick = 0;
            return;
        }

        var sequence = SpriteSheet.Sequences[Sequence];

        if (sequence.Frames.Length < 2)
        {
            return;
        }

        var passesPerSecond = SpriteInFps ? SpriteAnimationRate / sequence.EffectiveTotalTime : SpriteAnimationRate;
        var cycle = SpriteCycle + (deltaTime * passesPerSecond);
        SpriteCycle = SpriteLoop ? MathUtils.Fract(cycle) : MathUtils.Saturate(cycle);

        var (frame, _, _) = sequence.GetFrameAtPosition(SpriteCycle * sequence.EffectiveTotalTime);

        if (frame != SpriteFrame)
        {
            SetSpriteFrame(frame);
        }

        // A sequence that stopped at its end needs no more frames
        if (SpriteLoop || SpriteCycle < 1)
        {
            ui.RequestFrame();
        }
    }

    private void BuildSpriteSheet(Ui ui)
    {
        if (SpriteSheet == null)
        {
            return;
        }

        AdvanceSprites(ui);

        using var section = Sidebar.Section(ui, "Sprite Sheet");

        if (SequenceNames.Length > 1 && Sidebar.Dropdown(ui, "Sequence", SequenceNames, ref Sequence, ref SequenceOpen))
        {
            SpriteCycle = 0;
            SetSpriteFrame(0);
            Fit();
        }

        Sidebar.Info(ui, SpriteFrameText, string.Empty);

        if (Sidebar.Dropdown(ui, "Display", SpriteDisplayNames, ref SpriteDisplay, ref SpriteDisplayOpen))
        {
            Fit();
            Invalidate();
        }

        Sidebar.Checkbox(ui, "Autoplay", ref SpritePlaying);
        Sidebar.Checkbox(ui, "Loop", ref SpriteLoop);

        var sequence = SpriteSheet.Sequences[Sequence];

        if (Sidebar.SliderContinuous(ui, "Sprite Frame", string.Empty, ref SpriteFrameSlider) && sequence.Frames.Length > 0)
        {
            var frame = Math.Clamp((int)(SpriteFrameSlider * sequence.Frames.Length), 0, sequence.Frames.Length - 1);
            SpriteCycle = sequence.GetFrameStartTime(frame) / sequence.EffectiveTotalTime;
            SetSpriteFrame(frame);
        }

        var rateChanged = Sidebar.Checkbox(ui, "Animate in FPS", ref SpriteInFps);
        rateChanged |= Sidebar.SliderContinuous(ui, "Sprite Speed", string.Empty, ref SpriteRate);

        // The frame text shows the rate
        if (rateChanged)
        {
            SetSpriteFrame(SpriteFrame);
        }
    }
}
