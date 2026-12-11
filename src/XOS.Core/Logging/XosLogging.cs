using Serilog;

namespace XOS.Core.Logging;

public static class XosLogging
{
    public static void Configure(string portableRoot)
    {
        var directory = Path.Combine(Path.GetFullPath(portableRoot), "Logs");
        Directory.CreateDirectory(directory);
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Information()
            .Enrich.FromLogContext()
            .WriteTo.File(Path.Combine(directory, "xos-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 14, shared: true,
                outputTemplate: "{Timestamp:yyyy-MM-dd HH:mm:ss.fff zzz} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();
    }
}
