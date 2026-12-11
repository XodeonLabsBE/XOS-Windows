using System.Diagnostics;
using System.Text.Json;
using XOS.Core.Updates;

return await Updater.RunAsync(args);

internal static class Updater
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static async Task<int> RunAsync(string[] args)
    {
        var root = GetArgument(args, "--root");
        var stage = GetArgument(args, "--stage");
        var parentPid = GetArgument(args, "--wait-pid");
        if (string.IsNullOrWhiteSpace(root) || string.IsNullOrWhiteSpace(stage)) return 2;

        var resultPath = Path.Combine(Path.GetFullPath(root), "XOS-System", "Updates", "update-result.json");
        try
        {
            if (int.TryParse(parentPid, out var processId))
            {
                try { await Process.GetProcessById(processId).WaitForExitAsync(); }
                catch (ArgumentException) { }
            }
            var installed = await new UpdateService().InstallStagedAsync(root, stage);
            await WriteResultAsync(resultPath, new UpdateResult(true, installed.Version, installed.UpdatedFiles,
                "Update installed. XOS created rollback files at " + installed.BackupPath));
            StartXos(root);
            return 0;
        }
        catch (Exception ex)
        {
            await WriteResultAsync(resultPath, new UpdateResult(false, string.Empty, 0, ex.Message));
            if (File.Exists(Path.Combine(root, "XOS.exe"))) StartXos(root);
            return 1;
        }
    }

    private static string? GetArgument(string[] args, string name)
    {
        for (var index = 0; index + 1 < args.Length; index++)
            if (args[index].Equals(name, StringComparison.OrdinalIgnoreCase)) return args[index + 1];
        return null;
    }

    private static async Task WriteResultAsync(string path, UpdateResult result)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(result, JsonOptions));
        }
        catch { }
    }

    private static void StartXos(string root)
    {
        var executable = Path.Combine(Path.GetFullPath(root), "XOS.exe");
        var startInfo = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        startInfo.ArgumentList.Add("--portable-root");
        startInfo.ArgumentList.Add(Path.GetFullPath(root));
        Process.Start(startInfo);
    }

    private sealed record UpdateResult(bool Success, string Version, int UpdatedFiles, string Message);
}
