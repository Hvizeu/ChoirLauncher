using Avalonia;
using Avalonia.Fonts.Inter;
using ChoirLauncher.Core;

namespace ChoirLauncher.Desktop;

internal static class Program
{
    internal static DesktopRunLog? RunLog { get; private set; }

    [STAThread]
    public static void Main(string[] args)
    {
        try
        {
            var log = new ApplicationLog(ManagerStoragePaths.Resolve());
            RunLog = new DesktopRunLog(log);
            log.Write("INFO", "desktop-bootstrap",
                $"version={BuildInfo.Version} renderer=avalonia-platform-default");
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
            log.Write("INFO", "desktop-shutdown", "classic desktop lifetime exited normally");
        }
        catch (Exception ex)
        {
            RunLog?.UnhandledException(ex);
            Console.Error.WriteLine("Choir Launcher closed after an unexpected error. See the launcher log.");
            Environment.ExitCode = 1;
        }
    }

    public static AppBuilder BuildAvaloniaApp() => AppBuilder.Configure<App>()
        .UsePlatformDetect()
        .WithInterFont()
        .LogToTrace();
}
