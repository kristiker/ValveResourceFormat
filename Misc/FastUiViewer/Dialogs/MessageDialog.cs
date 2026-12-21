using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>Answer to a <see cref="MessageDialog"/> question.</summary>
internal enum DialogAnswer
{
    Cancel,
    Yes,
    No,
}

/// <summary>
/// The Windows message box, for warnings and questions that must be answered before going on. It shows on the
/// <see cref="DialogThread"/>, and answers arrive in callbacks on the UI thread, so nothing waits for it.
/// </summary>
internal static partial class MessageDialog
{
    private const uint MB_OKCANCEL = 0x1;
    private const uint MB_YESNOCANCEL = 0x3;
    private const uint MB_YESNO = 0x4;
    private const uint MB_ICONERROR = 0x10;
    private const uint MB_ICONWARNING = 0x30;
    private const uint MB_ICONINFORMATION = 0x40;
    private const int IDOK = 1;
    private const int IDYES = 6;
    private const int IDNO = 7;

    [LibraryImport("user32.dll", EntryPoint = "MessageBoxW", StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial int MessageBox(nint owner, string text, string caption, uint type);

    /// <summary>Owner window of the dialogs, set once the window exists.</summary>
    public static nint Owner { get; set; }

    public static void Info(string text, string caption) => Show(text, caption, MB_ICONINFORMATION, static _ => { });

    public static void Warning(string text, string caption) => Show(text, caption, MB_ICONWARNING, static _ => { });

    public static void Error(string text, string caption) => Show(text, caption, MB_ICONERROR, static _ => { });

    /// <summary>Asks to go on with OK or Cancel, then runs <paramref name="confirmed"/> or <paramref name="cancelled"/>.</summary>
    public static void Confirm(string text, string caption, Action confirmed, Action? cancelled = null)
        => Show(text, caption, MB_OKCANCEL | MB_ICONWARNING, result => Pick(result == IDOK, confirmed, cancelled));

    /// <summary>Asks a yes or no question, then runs <paramref name="yes"/> or <paramref name="no"/>.</summary>
    public static void AskYesNo(string text, string caption, Action yes, Action? no = null)
        => Show(text, caption, MB_YESNO | MB_ICONWARNING, result => Pick(result == IDYES, yes, no));

    /// <summary>Asks a yes, no or cancel question, then hands the answer to <paramref name="answered"/>.</summary>
    public static void AskYesNoCancel(string text, string caption, Action<DialogAnswer> answered)
    {
        Show(text, caption, MB_YESNOCANCEL | MB_ICONWARNING, result =>
        {
            var answer = result switch
            {
                IDYES => DialogAnswer.Yes,
                IDNO => DialogAnswer.No,
                _ => DialogAnswer.Cancel,
            };

            answered(answer);
        });
    }

    private static void Pick(bool accepted, Action accept, Action? decline)
    {
        if (accepted)
        {
            accept();
        }
        else
        {
            decline?.Invoke();
        }
    }

    /// <summary>Shows the box on the dialog thread; off Windows it prints the text and answers No, or Cancel without a No.</summary>
    private static void Show(string text, string caption, uint type, Action<int> answered)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine($"{caption}: {text}");
            answered(type == MB_YESNOCANCEL ? IDNO : 0);
            return;
        }

        var owner = Owner;
        DialogThread.Run(() => MessageBox(owner, text, caption, type), answered);
    }
}
