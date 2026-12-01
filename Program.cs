using System.Runtime.InteropServices;
using System.Windows;

namespace FileSync;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0 || string.Equals(args[0], "--ui", StringComparison.OrdinalIgnoreCase))
        {
            HideOwnConsoleWindow();
            var app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
            app.Run(new Ui.MainWindow());
            return 0;
        }

        return Cli.CliRunner.Run(args);
    }

    /// <summary>
    /// 控制台子系统程序在双击启动时会带出一个控制台窗口；仅当控制台由本进程独占时隐藏它。
    /// 从已有终端（如 PowerShell）启动时保留控制台，避免误隐藏用户的终端。
    /// </summary>
    private static void HideOwnConsoleWindow()
    {
        var handle = GetConsoleWindow();
        if (handle == IntPtr.Zero)
        {
            return;
        }

        var processes = new uint[1];
        if (GetConsoleProcessList(processes, 1) == 1)
        {
            ShowWindow(handle, 0);
        }
    }

    [DllImport("kernel32.dll")]
    private static extern IntPtr GetConsoleWindow();

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint GetConsoleProcessList(uint[] processList, uint processCount);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);
}