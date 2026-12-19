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

        // Files opened while the app runs go to its window, as in Source 2 Viewer
        if (Ipc.AreForwardable(args) && Ipc.TryForwardToExistingInstance(args))
        {
            return 0;
        }

        return AppHost.Run(new ViewerApp(), args);
    }
}
