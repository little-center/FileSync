using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using FileSync.Core;

namespace FileSync;

internal static class Program
{
    [STAThread]
    private static int Main(string[] args)
    {
        var remaining = new List<string>();
        var uiRequested = false;

        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            var name = arg.TrimStart('-');
            string? value = null;

            var equals = name.IndexOf('=');
            if (equals >= 0)
            {
                value = name[(equals + 1)..];
                name = name[..equals];
            }

            switch (name.ToLowerInvariant())
            {
                case "data-appdata":
                    try
                    {
                        ConfigStore.UseAppDataDirectory();
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"设置数据目录失败：{ex.Message}");
                        return 1;
                    }

                    break;

                case "data-dir":
                    if (value is null)
                    {
                        if (i + 1 >= args.Length)
                        {
                            Console.Error.WriteLine("--data-dir 需要一个目录参数");
                            return 2;
                        }

                        value = args[++i];
                    }

                    try
                    {
                        ConfigStore.UseDirectory(value);
                    }
                    catch (Exception ex)
                    {
                        Console.Error.WriteLine($"设置数据目录失败：{ex.Message}");
                        return 1;
                    }

                    break;

                case "ui":
                    uiRequested = true;
                    break;

                default:
                    remaining.Add(arg);
                    break;
            }
        }

        if (uiRequested || remaining.Count == 0)
        {
            HideOwnConsoleWindow();
            var app = new Application { ShutdownMode = ShutdownMode.OnLastWindowClose };
            app.Run(new Ui.MainWindow());
            return 0;
        }

        return Cli.CliRunner.Run(remaining.ToArray());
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