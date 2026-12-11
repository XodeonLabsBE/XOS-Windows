using System.Windows;
using Serilog;
using XOS.Core.Logging;
using XOS.Core.Storage;

namespace XOS.App;

public partial class App : Application
{
    private InstanceGate? _instanceGate;
    private StorageSession? _storage;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        try
        {
            var requestedRoot = GetOption(e.Args, "--portable-root");
            var root = PortableRootLocator.Resolve(requestedRoot, AppContext.BaseDirectory);
            var waitPidText = GetOption(e.Args, "--restart-after-pid");
            if (int.TryParse(waitPidText, out var waitPid))
            {
                try { await System.Diagnostics.Process.GetProcessById(waitPid).WaitForExitAsync(); }
                catch (ArgumentException) { }
            }
            XosLogging.Configure(root);
            Log.Information("XOS {Version} starting at portable root {Root}", typeof(App).Assembly.GetName().Version, root);
            ShowPendingUpdateResult(root);

            _instanceGate = InstanceGate.TryAcquire(root);
            if (!_instanceGate.IsPrimaryInstance)
                throw new InvalidOperationException("XOS is already running from this USB drive. Switch to the open XOS window.");

            _storage = await StorageSession.OpenAsync(root);
            Log.Information("Profile {ProfileId} opened; SQLite schema {SchemaVersion}", _storage.Profile.Id, await _storage.Database.GetSchemaVersionAsync());

            if (e.Args.Contains("--verify-storage", StringComparer.OrdinalIgnoreCase))
            {
                Log.Information("Storage verification passed. Profile and settings reopened successfully.");
                Shutdown(0);
                return;
            }

            var mainWindow = new MainWindow(_storage);
            MainWindow = mainWindow;
            mainWindow.Show();
        }
        catch (Exception ex)
        {
            Log.Error(ex, "XOS startup failed");
            MessageBox.Show(ex.Message, "XOS could not start", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        Log.Information("XOS stopped with exit code {ExitCode}", e.ApplicationExitCode);
        Log.CloseAndFlush();
        _instanceGate?.Dispose();
        base.OnExit(e);
    }

    private static string? GetOption(string[] args, string name)
    {
        for (var index = 0; index < args.Length; index++)
        {
            if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase) && index + 1 < args.Length)
                return args[index + 1];
        }
        return null;
    }

    private static void ShowPendingUpdateResult(string root)
    {
        var resultPath = Path.Combine(root, "XOS-System", "Updates", "update-result.json");
        if (!File.Exists(resultPath)) return;
        try
        {
            var result = System.Text.Json.JsonSerializer.Deserialize<UpdateStartupResult>(File.ReadAllText(resultPath), new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
            File.Delete(resultPath);
            if (result is null) return;
            MessageBox.Show(result.Message, result.Success ? "XOS update installed" : "XOS update rolled back", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        catch (Exception ex) { Log.Warning(ex, "Could not read the previous update result"); }
    }

    private sealed record UpdateStartupResult(bool Success, string Version, int UpdatedFiles, string Message);
}
