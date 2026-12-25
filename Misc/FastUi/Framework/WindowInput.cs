using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;
using SDL;
using static SDL.SDL3;

namespace FastUi;

/// <summary>Turns the SDL events of one window into the <see cref="InputState"/> of its UI.</summary>
internal sealed unsafe class WindowInput(Ui ui)
{
    /// <summary>Seconds between the presses of a double-click.</summary>
    private const double DoubleClickTime = 0.4;

    /// <summary>Logical pixels the second press of a double-click may land from the first, and a press may move.</summary>
    private const float DoubleClickSlop = 8;

    private readonly InputState Input = ui.Input;

    /// <summary>Touch contacts held on the window, in framebuffer pixels; the first two make a pinch.</summary>
    private readonly List<(SDL_FingerID Id, Vector2 Position)> Fingers = [];

    private double LastPressTime;
    private Vector2 LastPressPosition;

    /// <summary>Whether motion turns the view instead of moving the cursor, as while the cursor is hidden for mouse look.</summary>
    public bool Captured { get; set; }

    private Vector2 Position => new(Input.MouseX, Input.MouseY);

    /// <summary>Applies an event of the window; returns false for events that are not input.</summary>
    public bool Apply(SDL_Window* window, SDL_Event* e)
    {
        switch ((SDL_EventType)e->type)
        {
            case SDL_EventType.SDL_EVENT_MOUSE_MOTION:
                ApplyMotion(e->motion, SDL_GetWindowPixelDensity(window));
                return true;
            case SDL_EventType.SDL_EVENT_WINDOW_MOUSE_LEAVE:
                Leave();
                return true;
            case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_DOWN:
            case SDL_EventType.SDL_EVENT_MOUSE_BUTTON_UP:
                ApplyButton(e->button);
                return true;
            case SDL_EventType.SDL_EVENT_MOUSE_WHEEL:
                Input.WheelY += e->wheel.y;
                return true;
            case SDL_EventType.SDL_EVENT_KEY_DOWN:
            case SDL_EventType.SDL_EVENT_KEY_UP:
                ApplyKey(e->key);
                return true;
            case SDL_EventType.SDL_EVENT_TEXT_INPUT:
                ApplyText(Utf8StringMarshaller.ConvertToManaged(e->text.text)!);
                return true;
            case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_GAINED:
                ui.WindowFocused = true;
                return true;
            case SDL_EventType.SDL_EVENT_WINDOW_FOCUS_LOST:
                ui.WindowFocused = false;
                Input.ReleaseAll();
                return true;
            case SDL_EventType.SDL_EVENT_FINGER_DOWN:
            case SDL_EventType.SDL_EVENT_FINGER_MOTION:
            case SDL_EventType.SDL_EVENT_FINGER_UP:
            case SDL_EventType.SDL_EVENT_FINGER_CANCELED:
                ApplyFinger(window, e->tfinger);
                return true;
            case SDL_EventType.SDL_EVENT_PINCH_BEGIN:
            case SDL_EventType.SDL_EVENT_PINCH_UPDATE:
            case SDL_EventType.SDL_EVENT_PINCH_END:
                ApplyPinch(e->pinch);
                return true;
            case SDL_EventType.SDL_EVENT_DROP_FILE:
                Input.Dropped.Add(Utf8StringMarshaller.ConvertToManaged(e->drop.data)!);
                return true;
            default:
                return false;
        }
    }

    private void ApplyMotion(in SDL_MouseMotionEvent motion, float density)
    {
        if (Captured)
        {
            Input.CapturedDelta += new Vector2(motion.xrel, motion.yrel) * density;
            return;
        }

        Input.MouseX = motion.x * density;
        Input.MouseY = motion.y * density;
    }

    /// <summary>Ends hovering once the cursor left the window, except during a drag, which goes on outside.</summary>
    private void Leave()
    {
        if (Captured || Input.MouseDown || Input.RightDown || Input.MiddleDown)
        {
            return;
        }

        Input.MouseX = -1;
        Input.MouseY = -1;
    }

    private void ApplyButton(in SDL_MouseButtonEvent button)
    {
        var down = (bool)button.down;

        switch (button.Button)
        {
            case SDLButton.SDL_BUTTON_LEFT when down:
                PressLeft();
                Input.Touch = button.which is SDL_TOUCH_MOUSEID or SDL_PEN_MOUSEID;
                break;
            case SDLButton.SDL_BUTTON_LEFT:
                // A press that moved, such as a swipe, starts no double-click
                if (Vector2.Distance(Position, LastPressPosition) >= ui.Px(DoubleClickSlop))
                {
                    LastPressTime = 0;
                }

                Input.MouseDown = false;
                Input.MouseReleased = true;
                break;
            case SDLButton.SDL_BUTTON_RIGHT:
                Input.RightDown = down;
                Input.RightPressed |= down;
                Input.RightReleased |= !down;
                break;
            case SDLButton.SDL_BUTTON_MIDDLE:
                Input.MiddleDown = down;
                Input.MiddlePressed |= down;
                break;
            case SDLButton.SDL_BUTTON_X1 when down:
                Input.Keys.Add(UiKey.Back);
                break;
            case SDLButton.SDL_BUTTON_X2 when down:
                Input.Keys.Add(UiKey.Forward);
                break;
        }
    }

    private void PressLeft()
    {
        Input.MouseDown = true;
        Input.MousePressed = true;
        Input.DoubleClick = CountPress(Position);
    }

    /// <summary>Records a press at <paramref name="position"/>; returns whether it is the second of a double-click.</summary>
    public bool CountPress(Vector2 position)
    {
        var now = AppHost.Now;
        var isDouble = now - LastPressTime < DoubleClickTime && Vector2.Distance(position, LastPressPosition) < ui.Px(DoubleClickSlop);
        LastPressTime = isDouble ? 0 : now;
        LastPressPosition = position;
        return isDouble;
    }

    private void ApplyText(string text)
    {
        foreach (var character in text)
        {
            // Characters outside the BMP are rare in paths and searches, so they are dropped
            if (!char.IsControl(character) && !char.IsSurrogate(character))
            {
                Input.Typed.Add(character);
            }
        }
    }

    private void ApplyKey(in SDL_KeyboardEvent key)
    {
        var alt = (key.mod & (SDL_Keymod.SDL_KMOD_ALT | SDL_Keymod.SDL_KMOD_MODE)) != 0;
        Input.Ctrl = (key.mod & SDL_Keymod.SDL_KMOD_CTRL) != 0;
        Input.Shift = (key.mod & SDL_Keymod.SDL_KMOD_SHIFT) != 0;
        Input.Alt = alt;

        // Held keys go by position, so WASD moves the camera on every keyboard layout
        if (HeldKey(key.scancode) is { } held)
        {
            Input.SetHeld(held, key.down);
        }

        // Shortcuts go by the letter on the key
        if (key.down && PressedKey(key.key, alt) is { } pressed)
        {
            Input.Keys.Add(pressed);
        }
    }

    private static UiKey? HeldKey(SDL_Scancode scancode) => scancode switch
    {
        SDL_Scancode.SDL_SCANCODE_W => UiKey.W,
        SDL_Scancode.SDL_SCANCODE_A => UiKey.A,
        SDL_Scancode.SDL_SCANCODE_S => UiKey.S,
        SDL_Scancode.SDL_SCANCODE_D => UiKey.D,
        SDL_Scancode.SDL_SCANCODE_Q => UiKey.Q,
        SDL_Scancode.SDL_SCANCODE_E => UiKey.E,
        SDL_Scancode.SDL_SCANCODE_C => UiKey.C,
        SDL_Scancode.SDL_SCANCODE_F => UiKey.F,
        SDL_Scancode.SDL_SCANCODE_O => UiKey.O,
        SDL_Scancode.SDL_SCANCODE_V => UiKey.V,
        SDL_Scancode.SDL_SCANCODE_X => UiKey.X,
        SDL_Scancode.SDL_SCANCODE_Y => UiKey.Y,
        SDL_Scancode.SDL_SCANCODE_Z => UiKey.Z,
        SDL_Scancode.SDL_SCANCODE_ESCAPE => UiKey.Escape,
        SDL_Scancode.SDL_SCANCODE_SPACE => UiKey.Space,
        SDL_Scancode.SDL_SCANCODE_UP => UiKey.Up,
        SDL_Scancode.SDL_SCANCODE_DOWN => UiKey.Down,
        SDL_Scancode.SDL_SCANCODE_LEFT => UiKey.Left,
        SDL_Scancode.SDL_SCANCODE_RIGHT => UiKey.Right,
        SDL_Scancode.SDL_SCANCODE_1 => UiKey.One,
        SDL_Scancode.SDL_SCANCODE_2 => UiKey.Two,
        SDL_Scancode.SDL_SCANCODE_3 => UiKey.Three,
        SDL_Scancode.SDL_SCANCODE_4 => UiKey.Four,
        SDL_Scancode.SDL_SCANCODE_LSHIFT or SDL_Scancode.SDL_SCANCODE_RSHIFT => UiKey.Shift,
        SDL_Scancode.SDL_SCANCODE_LCTRL or SDL_Scancode.SDL_SCANCODE_RCTRL => UiKey.Ctrl,
        SDL_Scancode.SDL_SCANCODE_LALT or SDL_Scancode.SDL_SCANCODE_RALT => UiKey.Alt,
        _ => null,
    };

    private static UiKey? PressedKey(SDL_Keycode key, bool alt) => key switch
    {
        SDL_Keycode.SDLK_UP => UiKey.Up,
        SDL_Keycode.SDLK_DOWN => UiKey.Down,
        SDL_Keycode.SDLK_LEFT when alt => UiKey.Back,
        SDL_Keycode.SDLK_RIGHT when alt => UiKey.Forward,
        SDL_Keycode.SDLK_LEFT => UiKey.Left,
        SDL_Keycode.SDLK_RIGHT => UiKey.Right,
        SDL_Keycode.SDLK_PAGEUP => UiKey.PageUp,
        SDL_Keycode.SDLK_PAGEDOWN => UiKey.PageDown,
        SDL_Keycode.SDLK_HOME => UiKey.Home,
        SDL_Keycode.SDLK_END => UiKey.End,
        SDL_Keycode.SDLK_RETURN or SDL_Keycode.SDLK_KP_ENTER => UiKey.Enter,
        SDL_Keycode.SDLK_BACKSPACE => UiKey.Backspace,
        SDL_Keycode.SDLK_ESCAPE => UiKey.Escape,
        SDL_Keycode.SDLK_TAB => UiKey.Tab,
        SDL_Keycode.SDLK_DELETE => UiKey.Delete,
        SDL_Keycode.SDLK_SPACE => UiKey.Space,
        SDL_Keycode.SDLK_LSHIFT or SDL_Keycode.SDLK_RSHIFT => UiKey.Shift,
        SDL_Keycode.SDLK_LCTRL or SDL_Keycode.SDLK_RCTRL => UiKey.Ctrl,
        SDL_Keycode.SDLK_LALT or SDL_Keycode.SDLK_RALT => UiKey.Alt,
        SDL_Keycode.SDLK_APPLICATION or SDL_Keycode.SDLK_MENU => UiKey.ContextMenu,
        SDL_Keycode.SDLK_F3 => UiKey.F3,
        SDL_Keycode.SDLK_F4 => UiKey.F4,
        SDL_Keycode.SDLK_F5 => UiKey.F5,
        SDL_Keycode.SDLK_F10 => UiKey.F10,
        SDL_Keycode.SDLK_F11 => UiKey.F11,
        SDL_Keycode.SDLK_A => UiKey.A,
        SDL_Keycode.SDLK_C => UiKey.C,
        SDL_Keycode.SDLK_D => UiKey.D,
        SDL_Keycode.SDLK_E => UiKey.E,
        SDL_Keycode.SDLK_F => UiKey.F,
        SDL_Keycode.SDLK_H => UiKey.H,
        SDL_Keycode.SDLK_L => UiKey.L,
        SDL_Keycode.SDLK_O => UiKey.O,
        SDL_Keycode.SDLK_Q => UiKey.Q,
        SDL_Keycode.SDLK_R => UiKey.R,
        SDL_Keycode.SDLK_S => UiKey.S,
        SDL_Keycode.SDLK_U => UiKey.U,
        SDL_Keycode.SDLK_V => UiKey.V,
        SDL_Keycode.SDLK_W => UiKey.W,
        SDL_Keycode.SDLK_X => UiKey.X,
        SDL_Keycode.SDLK_Y => UiKey.Y,
        SDL_Keycode.SDLK_Z => UiKey.Z,
        SDL_Keycode.SDLK_0 or SDL_Keycode.SDLK_KP_0 => UiKey.Zero,
        SDL_Keycode.SDLK_1 => UiKey.One,
        SDL_Keycode.SDLK_2 => UiKey.Two,
        SDL_Keycode.SDLK_3 => UiKey.Three,
        SDL_Keycode.SDLK_4 => UiKey.Four,
        SDL_Keycode.SDLK_EQUALS or SDL_Keycode.SDLK_PLUS or SDL_Keycode.SDLK_KP_PLUS => UiKey.Plus,
        SDL_Keycode.SDLK_MINUS or SDL_Keycode.SDLK_KP_MINUS => UiKey.Minus,
        _ => null,
    };

    /// <summary>Follows touch contacts, adding the travel and spread of two fingers to the input. One finger also arrives as the mouse.</summary>
    private void ApplyFinger(SDL_Window* window, in SDL_TouchFingerEvent finger)
    {
        int width;
        int height;
        SDL_GetWindowSizeInPixels(window, &width, &height);

        var id = finger.fingerID;
        var position = new Vector2(finger.x * width, finger.y * height);
        var index = Fingers.FindIndex(held => held.Id == id);
        var wasPinching = Fingers.Count >= 2;
        var previous = wasPinching ? Pinch() : default;

        if (finger.type is SDL_EventType.SDL_EVENT_FINGER_UP or SDL_EventType.SDL_EVENT_FINGER_CANCELED)
        {
            if (index >= 0)
            {
                Fingers.RemoveAt(index);
            }
        }
        else if (index >= 0)
        {
            Fingers[index] = (id, position);
        }
        else
        {
            Fingers.Add((id, position));
        }

        Input.GestureActive = Fingers.Count >= 2;

        if (!Input.GestureActive)
        {
            return;
        }

        var (center, distance) = Pinch();
        Input.GestureCenter = center;

        // A finger landing or lifting moves the pair, which is no pinch
        if (wasPinching && finger.type == SDL_EventType.SDL_EVENT_FINGER_MOTION && previous.Distance > 0 && distance > 0)
        {
            Input.GesturePan += center - previous.Center;
            Input.GestureZoom *= distance / previous.Distance;
        }
    }

    /// <summary>Point between the first two fingers and their distance.</summary>
    private (Vector2 Center, float Distance) Pinch()
    {
        var first = Fingers[0].Position;
        var second = Fingers[1].Position;
        return ((first + second) / 2, Vector2.Distance(first, second));
    }

    /// <summary>Zooms at the cursor with a touchpad pinch.</summary>
    private void ApplyPinch(in SDL_PinchFingerEvent pinch)
    {
        Input.GestureActive = pinch.type != SDL_EventType.SDL_EVENT_PINCH_END;
        Input.GestureCenter = Position;

        if (pinch.type == SDL_EventType.SDL_EVENT_PINCH_UPDATE && pinch.scale > 0)
        {
            Input.GestureZoom *= pinch.scale;
        }
    }
}
