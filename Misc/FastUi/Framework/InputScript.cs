using System.Globalization;

namespace FastUi;

/// <summary>
/// Plays input from a text file, one command per line, for recording demos:
/// <c>wait ms</c>, <c>ready</c>, <c>move x y [ms]</c>, <c>click x y [ctrl|shift]</c>, <c>dclick x y</c>, <c>rclick x y</c>, <c>mclick x y</c>,
/// <c>drag x1 y1 x2 y2 ms [HeldKey]</c>, <c>rdrag x1 y1 x2 y2 ms [HeldKey]</c>, <c>wheel n [x y]</c>, <c>type text</c>,
/// <c>key Name [ctrl]</c> and <c>hold Name ms</c>. Coordinates are in logical pixels.
/// </summary>
internal sealed class InputScript
{
    private const double GlideSeconds = 0.35;

    private readonly string[][] Commands;
    private int Index;
    private double StepStart = double.NaN;
    private int StepFrame;
    private float StartX;
    private float StartY;
    private float X = -1;
    private float Y = -1;

    public InputScript(string path)
    {
        Commands = [.. File.ReadAllLines(path)
            .Select(static line => line.Trim())
            .Where(static line => line.Length > 0 && !line.StartsWith('#'))
            .Select(static line => line.Split(' ', 2) is [var name, var rest] && name == "type" ? [name, rest] : line.Split(' ', StringSplitOptions.RemoveEmptyEntries))];
    }

    public bool Done => Index >= Commands.Length;

    /// <summary>Sets this frame's input at <paramref name="now"/> seconds, and the cursor the recorder draws.</summary>
    public void Apply(InputState input, float scale, double now, bool appReady, Recorder recorder)
    {
        var clicked = false;

        // Modifiers only last the frame of the key they go with
        input.Ctrl = false;
        input.Shift = false;

        while (!Done)
        {
            var command = Commands[Index];

            if (double.IsNaN(StepStart))
            {
                StepStart = now;
                StepFrame = 0;
                StartX = X;
                StartY = Y;
            }

            var elapsed = now - StepStart;
            var finished = Step(command, input, scale, elapsed, appReady, ref clicked);
            StepFrame++;

            if (!finished)
            {
                break;
            }

            Index++;
            StepStart = double.NaN;

            // Commands that take no time run in the same frame as the next one
            if (command[0] is not ("wait" or "ready" or "key" or "type"))
            {
                break;
            }
        }

        input.MouseX = X * scale;
        input.MouseY = Y * scale;
        recorder.CursorX = X * scale;
        recorder.CursorY = Y * scale;

        if (clicked)
        {
            recorder.LastClickTime = now;
        }
    }

    private bool Step(string[] command, InputState input, float scale, double elapsed, bool appReady, ref bool clicked)
    {
        switch (command[0])
        {
            case "wait":
                return elapsed * 1000 >= Number(command, 1);

            case "ready":
                return appReady;

            case "move":
                return Glide(Number(command, 1), Number(command, 2), elapsed, command.Length > 3 ? Number(command, 3) / 1000 : GlideSeconds);

            case "click" or "dclick" or "rclick" or "mclick":
                if (!Glide(Number(command, 1), Number(command, 2), elapsed, GlideSeconds))
                {
                    return false;
                }

                input.Ctrl = command.Length > 3 && command[3] == "ctrl";
                input.Shift = command.Length > 3 && command[3] == "shift";
                return Click(command[0], input, ref clicked);

            case "drag" or "rdrag":
                return Drag(command, input, elapsed);

            case "wheel":
                if (command.Length > 3 && !Glide(Number(command, 2), Number(command, 3), elapsed, GlideSeconds))
                {
                    return false;
                }

                input.WheelY = (float)Number(command, 1);
                return true;

            case "type":
                input.Typed.AddRange(command[1]);
                return true;

            case "key":
                input.Ctrl = command.Length > 2 && command[2] == "ctrl";
                input.Keys.Add(Enum.Parse<UiKey>(command[1]));
                return true;

            case "hold":
                var key = Enum.Parse<UiKey>(command[1]);
                var holding = elapsed * 1000 < Number(command, 2);
                input.SetHeld(key, holding);
                return !holding;

            default:
                throw new InvalidDataException($"Unknown script command {command[0]}");
        }
    }

    private bool Click(string kind, InputState input, ref bool clicked)
    {
        // Mark the first frame at the target, then press, then release
        if (ClickFrame == 0)
        {
            ClickFrame = 1;
            return false;
        }

        if (ClickFrame == 1)
        {
            ClickFrame = 2;
            clicked = true;

            if (kind == "rclick")
            {
                input.RightDown = true;
                input.RightPressed = true;
            }
            else if (kind == "mclick")
            {
                input.MiddleDown = true;
                input.MiddlePressed = true;
            }
            else
            {
                input.MouseDown = true;
                input.MousePressed = true;
                input.DoubleClick = kind == "dclick";
            }

            return false;
        }

        ClickFrame = 0;

        if (kind == "rclick")
        {
            input.RightDown = false;
            input.RightReleased = true;
        }
        else if (kind == "mclick")
        {
            input.MiddleDown = false;
        }
        else
        {
            input.MouseDown = false;
            input.MouseReleased = true;
        }

        return true;
    }

    private int ClickFrame;

    private bool Drag(string[] command, InputState input, double elapsed)
    {
        var right = command[0] == "rdrag";
        var seconds = Number(command, 5) / 1000;
        UiKey? held = command.Length > 6 ? Enum.Parse<UiKey>(command[6]) : null;

        if (DragPhase == 0)
        {
            if (!Glide(Number(command, 1), Number(command, 2), elapsed, GlideSeconds))
            {
                return false;
            }

            DragPhase = 1;
            DragStart = elapsed;

            if (held is { } key)
            {
                input.SetHeld(key, true);
            }

            SetButton(input, right, down: true, pressed: true);
            return false;
        }

        var t = Math.Clamp((elapsed - DragStart) / seconds, 0, 1);
        X = (float)(Number(command, 1) + ((Number(command, 3) - Number(command, 1)) * t));
        Y = (float)(Number(command, 2) + ((Number(command, 4) - Number(command, 2)) * t));
        SetButton(input, right, down: true, pressed: false);

        if (t < 1)
        {
            return false;
        }

        DragPhase = 0;
        SetButton(input, right, down: false, pressed: false);

        if (held is { } released)
        {
            input.SetHeld(released, false);
        }
        return true;
    }

    private int DragPhase;
    private double DragStart;

    private static void SetButton(InputState input, bool right, bool down, bool pressed)
    {
        if (right)
        {
            input.RightDown = down;
            input.RightPressed = pressed;
            input.RightReleased = !down;
        }
        else
        {
            input.MouseDown = down;
            input.MousePressed = pressed;
            input.MouseReleased = !down;
        }
    }

    /// <summary>Moves the cursor toward a point with an ease; returns true once there.</summary>
    private bool Glide(double x, double y, double elapsed, double seconds)
    {
        if (StartX < 0 || seconds <= 0)
        {
            X = (float)x;
            Y = (float)y;
            return true;
        }

        var t = Math.Clamp(elapsed / seconds, 0, 1);
        var eased = t * t * (3 - (2 * t));
        X = (float)(StartX + ((x - StartX) * eased));
        Y = (float)(StartY + ((y - StartY) * eased));
        return t >= 1;
    }

    private static double Number(string[] command, int index) => double.Parse(command[index], CultureInfo.InvariantCulture);
}
