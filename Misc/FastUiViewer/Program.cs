namespace FastUi;

internal static class Program
{
    // The folder picker is a shell COM object, which needs a single threaded apartment
    [STAThread]
    private static int Main(string[] args)
    {
        if (OperatingSystem.IsWindows() && args is [AppInstaller.UninstallArgument])
        {
            AppInstaller.Uninstall();
            return 0;
        }

        return AppHost.Run(new ViewerApp(), args);
    }
}
