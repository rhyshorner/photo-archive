using System.Diagnostics;
using Avalonia;
using Avalonia.Logging;

namespace PhotoArchive.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var diagnostics = new TraceSource("PhotoArchive.Desktop", SourceLevels.Information);
        try
        {
            diagnostics.TraceInformation("Starting PhotoArchive.");
            return AppBuilder.Configure(() => new App(new MainWindowViewModel()))
                .UsePlatformDetect()
                .LogToTrace(LogEventLevel.Warning)
                .StartWithClassicDesktopLifetime(args);
        }
        catch (Exception exception)
        {
            diagnostics.TraceEvent(TraceEventType.Critical, 1, "Desktop startup or execution failed ({0}).",
                exception.GetType().Name);
            throw;
        }
        finally
        {
            diagnostics.Flush();
            diagnostics.Close();
        }
    }
}
