using ChoirLauncher.Core;

namespace ChoirLauncher.Desktop;

internal sealed class DesktopRunLog(ApplicationLog log)
{
    private bool opened;

    public void WindowOpened()
    {
        opened = true;
        log.Write("INFO", "desktop-window-opened", "Main window opened.");
    }

    public void UnhandledException(Exception error) =>
        log.Write("ERROR", opened ? "desktop-runtime-failed" : "desktop-startup-failed", error.ToString());
}
