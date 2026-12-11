using System.Windows.Input;

namespace XOS.App.Presentation;

public sealed class RelayCommand(Action execute, Func<bool>? canExecute = null) : ICommand
{
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => canExecute?.Invoke() ?? true;
    public void Execute(object? parameter) => execute();
    public void NotifyCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

public static class XosRestart
{
    public static void Start(string root)
    {
        var executable = Environment.ProcessPath ?? throw new InvalidOperationException("The XOS executable path could not be determined.");
        var restart = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true };
        restart.ArgumentList.Add("--portable-root");
        restart.ArgumentList.Add(root);
        restart.ArgumentList.Add("--restart-after-pid");
        restart.ArgumentList.Add(Environment.ProcessId.ToString());
        System.Diagnostics.Process.Start(restart);
        System.Windows.Application.Current.Shutdown();
    }
}
