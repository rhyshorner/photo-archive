using System.Diagnostics;
using Avalonia;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Application.Metadata;
using PhotoArchive.Infrastructure.Inventory;
using PhotoArchive.Infrastructure.Metadata;

namespace PhotoArchive.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var diagnostics = new TraceSource("PhotoArchive.Desktop", SourceLevels.Information);
        var workspace = args is ["--workspace", var selected] ? selected :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoArchive");
        using var shutdown = new CancellationTokenSource();
        SqliteCatalogue? catalogue = null;
        ExifToolProvider? provider = null;
        Task? worker = null;
        try
        {
            MainWindowViewModel viewModel;
            try
            {
                catalogue = new SqliteCatalogue(workspace, TimeProvider.System);
                var files = new WindowsArchiveFileSystem();
                var log = new OperationLog(catalogue.WorkspacePath);
                var executable = Environment.GetEnvironmentVariable("PHOTOARCHIVE_EXIFTOOL");
                provider = new ExifToolProvider(executable);
                var extractor = new MetadataWorker(catalogue, catalogue, files,
                    new WindowsMetadataFiles(files), provider, TimeProvider.System);
                var scanner = new ScanWorker(catalogue, files, TimeProvider.System, log.Write, extractor);
                viewModel = new MainWindowViewModel(new InventoryService(catalogue, files, TimeProvider.System),
                    workspace, catalogue, !string.IsNullOrWhiteSpace(executable));
                worker = Task.Run(() => scanner.RunAsync(shutdown.Token));
            }
            catch (Exception exception)
            {
                diagnostics.TraceEvent(TraceEventType.Error, 1, "Opening the catalogue failed ({0}).", exception.GetType().Name);
                viewModel = new MainWindowViewModel(null, workspace);
            }

            return AppBuilder.Configure(() => new App(viewModel))
                .UsePlatformDetect()
                .StartWithClassicDesktopLifetime([]);
        }
        catch (Exception exception)
        {
            diagnostics.TraceEvent(TraceEventType.Critical, 1, "Desktop startup or execution failed ({0}).",
                exception.GetType().Name);
            throw;
        }
        finally
        {
            shutdown.Cancel();
            try
            {
                if (worker is null || worker.Wait(TimeSpan.FromSeconds(5)))
                {
                    provider?.Dispose();
                    catalogue?.Dispose();
                }
            }
            catch (Exception exception)
            {
                diagnostics.TraceEvent(TraceEventType.Warning, 2, "Catalogue shutdown deferred ({0}).", exception.GetType().Name);
            }

            diagnostics.Flush();
            diagnostics.Close();
        }
    }
}
