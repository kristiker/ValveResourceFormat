using System.Runtime.InteropServices;

namespace FastUi;

/// <summary>Answer to a <see cref="MessageDialog"/> question.</summary>
internal enum DialogAnswer
{
    Cancel,
    Yes,
    No,
}

/// <summary>The Windows message box, for warnings and questions that must be answered before going on.</summary>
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

    public static void Info(string text, string caption) => Show(text, caption, MB_ICONINFORMATION);

    public static void Warning(string text, string caption) => Show(text, caption, MB_ICONWARNING);

    public static void Error(string text, string caption) => Show(text, caption, MB_ICONERROR);

    /// <summary>Asks to go on with OK or Cancel; false when cancelled or not on Windows.</summary>
    public static bool Confirm(string text, string caption) => Show(text, caption, MB_OKCANCEL | MB_ICONWARNING) == IDOK;

    /// <summary>Asks a yes or no question; false for no or when not on Windows.</summary>
    public static bool AskYesNo(string text, string caption) => Show(text, caption, MB_YESNO | MB_ICONWARNING) == IDYES;

    /// <summary>Asks a yes, no or cancel question; <see cref="DialogAnswer.No"/> when not on Windows.</summary>
    public static DialogAnswer AskYesNoCancel(string text, string caption)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine($"{caption}: {text}");
            return DialogAnswer.No;
        }

        return Show(text, caption, MB_YESNOCANCEL | MB_ICONWARNING) switch
        {
            IDYES => DialogAnswer.Yes,
            IDNO => DialogAnswer.No,
            _ => DialogAnswer.Cancel,
        };
    }

    private static int Show(string text, string caption, uint type)
    {
        if (!OperatingSystem.IsWindows())
        {
            Console.WriteLine($"{caption}: {text}");
            return 0;
        }

        return MessageBox(Owner, text, caption, type);
    }
}
