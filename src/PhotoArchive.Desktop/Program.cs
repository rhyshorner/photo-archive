using System.Diagnostics;
using Avalonia;
using PhotoArchive.Application.Inventory;
using PhotoArchive.Infrastructure.Inventory;

namespace PhotoArchive.Desktop;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args is ["--ocr-host"]) return OcrHost.RunAsync().GetAwaiter().GetResult();
        var diagnostics = new TraceSource("PhotoArchive.Desktop", SourceLevels.Information);
        var workspace = args is ["--workspace", var selected] ? selected :
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PhotoArchive");
        var preferences = WorkspacePreferences.Load(workspace);
        WorkspacePreferences.ApplyEnvironment(preferences);
        SqliteCatalogue? catalogue = null;
        DesktopWorkers? workers = null;
        try
        {
            MainWindowViewModel viewModel;
            try
            {
                catalogue = new SqliteCatalogue(workspace, TimeProvider.System);
                workers = DesktopWorkers.Create(catalogue, diagnostics, Environment.GetEnvironmentVariable);
                viewModel = new MainWindowViewModel(new InventoryService(catalogue, new WindowsArchiveFileSystem(), TimeProvider.System),
                    workspace, catalogue, catalogue, catalogue, catalogue, workers);
                workers.Start();
                viewModel.Activate = async paths =>
                {
                    if (catalogue.GetOverview().ActiveJobs != 0)
                        throw new InventoryPolicyException("Finish or cancel outstanding jobs in Jobs, then try activation again.");
                    string? Resolve(string key) => paths.TryGetValue(key, out var path)
                        ? (path.Length == 0 ? null : path) : Environment.GetEnvironmentVariable(key);
                    var replacement = await Task.Run(() => DesktopWorkers.Create(catalogue, diagnostics, Resolve));
                    var previous = workers;
                    try
                    {
                        if (WorkspacePreferences.ComponentNames.Keys.Any(key =>
                            !string.IsNullOrEmpty(Resolve(key)) && (paths.ContainsKey(key) || previous.Loaded(key)) && !replacement.Loaded(key)))
                            throw new InventoryPolicyException("A component could not start. Check its files in Components and retry.");
                        if (catalogue.GetOverview().ActiveJobs != 0)
                            throw new InventoryPolicyException("Wait for Jobs to finish before activating.");
                        await previous.StopAsync();
                        workers = replacement;
                        WorkspacePreferences.ApplyComponents(paths);
                        workers.Start();
                        viewModel.ReplaceTools(workers);
                        previous.Dispose();
                    }
                    catch
                    {
                        if (workers != replacement) replacement.Dispose();
                        throw;
                    }
                };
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
            try
            {
                if (workers is null || workers.StopAsync().Wait(TimeSpan.FromSeconds(5)))
                {
                    workers?.Dispose();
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
