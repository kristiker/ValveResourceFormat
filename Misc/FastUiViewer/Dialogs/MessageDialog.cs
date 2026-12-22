using System.Text;

namespace FastUi;

/// <summary>Answer to a <see cref="MessageDialog"/> question.</summary>
internal enum DialogAnswer
{
    Cancel,
    Yes,
    No,
}

/// <summary>
/// Windows for warnings and questions that must be answered before going on, shown one at a time. Answers arrive in
/// callbacks on the UI thread, so nothing waits for them.
/// </summary>
internal static class MessageDialog
{
    private const float MinWidth = 360;
    private const float MaxTextWidth = 520;
    private const float LineHeight = 18;
    private const float ButtonWidth = 88;
    private const float ButtonHeight = 26;

    private sealed record Message(string Text, string Caption, (string Label, DialogAnswer Answer)[] Buttons, Action<DialogAnswer>? Answered);

    private static readonly (string, DialogAnswer)[] Ok = [("OK", DialogAnswer.Yes)];
    private static readonly (string, DialogAnswer)[] OkCancel = [("OK", DialogAnswer.Yes), ("Cancel", DialogAnswer.Cancel)];
    private static readonly (string, DialogAnswer)[] YesNo = [("Yes", DialogAnswer.Yes), ("No", DialogAnswer.No)];
    private static readonly (string, DialogAnswer)[] YesNoCancel = [("Yes", DialogAnswer.Yes), ("No", DialogAnswer.No), ("Cancel", DialogAnswer.Cancel)];

    private static readonly Queue<Message> Waiting = new();
    private static readonly Dialog Window = new();

    /// <summary>Whether a message is shown or its answer is on the way.</summary>
    private static bool Showing;

    public static void Info(string text, string caption) => Show(new Message(text, caption, Ok, null));

    public static void Warning(string text, string caption) => Show(new Message(text, caption, Ok, null));

    public static void Error(string text, string caption) => Show(new Message(text, caption, Ok, null));

    /// <summary>Asks to go on with OK or Cancel, then runs <paramref name="confirmed"/> or <paramref name="cancelled"/>.</summary>
    public static void Confirm(string text, string caption, Action confirmed, Action? cancelled = null)
        => Show(new Message(text, caption, OkCancel, answer => Pick(answer, confirmed, cancelled)));

    /// <summary>Asks a yes or no question, then runs <paramref name="yes"/> or <paramref name="no"/>.</summary>
    public static void AskYesNo(string text, string caption, Action yes, Action? no = null)
        => Show(new Message(text, caption, YesNo, answer => Pick(answer, yes, no)));

    /// <summary>Asks a yes, no or cancel question, then hands the answer to <paramref name="answered"/>.</summary>
    public static void AskYesNoCancel(string text, string caption, Action<DialogAnswer> answered)
        => Show(new Message(text, caption, YesNoCancel, answered));

    private static void Pick(DialogAnswer answer, Action accept, Action? decline)
    {
        if (answer == DialogAnswer.Yes)
        {
            accept();
        }
        else
        {
            decline?.Invoke();
        }
    }

    private static void Show(Message message)
    {
        if (Showing)
        {
            Waiting.Enqueue(message);
            return;
        }

        Showing = true;

        var scale = AppHost.UiScale;
        var lines = WrapLines(message.Text, MaxTextWidth * scale, out var widest);

        // One more pixel keeps rounding from clipping the widest line
        var width = Math.Max(MinWidth, (widest / scale) + (Dialog.Padding * 2) + 1);
        var height = (lines.Length * LineHeight) + Dialog.Gap + ButtonHeight + (Dialog.Padding * 2);

        // Closing the window without a button cancels
        var answer = DialogAnswer.Cancel;

        Window.Open(message.Caption, width, height, ui =>
        {
            if (Build(ui, message, lines) is { } picked)
            {
                answer = picked;
                Window.Close();
            }
        }, () => AppHost.Post(() => Finish(message, answer)));
    }

    /// <summary>Hands over the answer, then shows the next message.</summary>
    private static void Finish(Message message, DialogAnswer answer)
    {
        Showing = false;
        message.Answered?.Invoke(answer);

        if (!Showing && Waiting.TryDequeue(out var next))
        {
            Show(next);
        }
    }

    /// <summary>Builds the text and buttons; returns the answer of a pressed button. Enter presses the first, and Ctrl+C copies the text.</summary>
    private static DialogAnswer? Build(Ui ui, Message message, string[] lines)
    {
        DialogAnswer? picked = null;

        using (ui.Node().ExpandWidth().ExpandHeight().FlowDir(Axis.Y).Enter())
        {
            for (var i = 0; i < lines.Length; i++)
            {
                using var id = ui.PushId(i);
                using var line = ui.Node().ExpandWidth().Height(LineHeight).AlignContentY(0.5f).Enter();
                ui.Text(lines[i]);
            }
        }

        using (ui.Node().ExpandWidth().Height(ButtonHeight).Gap(8).Enter())
        {
            ui.Node().ExpandWidth();

            for (var i = 0; i < message.Buttons.Length; i++)
            {
                using var id = ui.PushId(i);
                using var button = ui.Node().Width(ButtonWidth).Enter();

                if (Sidebar.Button(ui, message.Buttons[i].Label))
                {
                    picked = message.Buttons[i].Answer;
                }
            }
        }

        if (ui.Input.CtrlPressed(UiKey.C))
        {
            Clipboard.SetText($"{message.Caption}\n\n{message.Text}");
        }

        // A button focused with Tab already took its Enter
        if (picked == null && ui.Input.Take(UiKey.Enter))
        {
            picked = message.Buttons[0].Answer;
        }

        return picked;
    }

    /// <summary>Splits text into lines of at most <paramref name="maxWidth"/> pixels, breaking at spaces, and within words that are too long.</summary>
    private static string[] WrapLines(string text, float maxWidth, out float widest)
    {
        var lines = new List<string>();
        var line = new StringBuilder();
        widest = 0;

        foreach (var paragraph in text.ReplaceLineEndings("\n").Split('\n'))
        {
            foreach (var word in paragraph.Split(' '))
            {
                if (line.Length > 0 && Sidebar.SmallFont.Measure($"{line} {word}") > maxWidth)
                {
                    lines.Add(line.ToString());
                    line.Clear();
                }

                if (line.Length > 0)
                {
                    line.Append(' ');
                }

                foreach (var character in word)
                {
                    if (line.Length > 0 && Sidebar.SmallFont.Measure($"{line}{character}") > maxWidth)
                    {
                        lines.Add(line.ToString());
                        line.Clear();
                    }

                    line.Append(character);
                }
            }

            lines.Add(line.ToString());
            line.Clear();
        }

        foreach (var wrapped in lines)
        {
            widest = Math.Max(widest, Sidebar.SmallFont.Measure(wrapped));
        }

        return [.. lines];
    }
}
