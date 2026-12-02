using System.IO;
using FileSync.Core;

namespace FileSync.Cli;

public static class CliRunner
{
    private const string UsageText =
        """
        FileSync - 基于 SFTP / 本地路径的文件同步工具

        用法：
          FileSync.exe                            启动图形界面（数据文件放在程序同级目录）
          FileSync.exe --data-appdata             启动图形界面，数据文件放在 %APPDATA%\FileSync
          FileSync.exe --data-dir <目录>          启动图形界面，数据文件放在指定目录
          FileSync.exe --help                     显示帮助
          FileSync.exe --version                  显示版本

        数据目录：
          默认（不带数据目录参数）                与程序同级的目录
          --data-appdata                          使用 %APPDATA%\FileSync
          --data-dir <目录>                       使用指定目录（不存在会自动创建）

          数据文件包括 configs.index.json、FileSync.settings.json 和默认的 configs 目录。
          该参数可与下面的任何命令组合，也可以单独使用以进入界面。

        配置管理：
          --config-dir <目录>                     设置新建配置文件的存放目录
          --list                                  列出索引表中的所有配置
          --show <名称>                           显示配置文件内容（JSON）
          --add <名称> --left <端点> --right <端点> [选项]
                                                  新建配置文件并登记到索引表
          --import <文件>                         把已有的配置文件添加到索引表
          --set <名称> [选项]                     修改已有配置文件
          --remove <名称>                         从索引表移除配置（不删除配置文件）

        执行同步：
          --sync <名称|all> [--dry-run]           执行同步，all 表示全部配置

        端点格式：
          本地路径： D:\data\docs
          SFTP：     sftp://用户名:密码@主机:端口/远程路径
                     sftp://用户名@主机/远程路径 配合 --left-key / --right-key

        选项：
          --direction <two-way|l2r|r2l>           同步方向，默认 two-way（l2r 为 ① → ②）
          --exclude <规则1,规则2>                 过滤规则，可重复，对 ① 与 ② 同时生效
          --left-key <私钥文件>                   ① 端 SFTP 私钥
          --left-key-pass <私钥密码>
          --right-key <私钥文件>                  ② 端 SFTP 私钥
          --right-key-pass <私钥密码>
          --keep-extra                            镜像时不删除目标端多余文件
          --delete-extra                          镜像时删除目标端多余文件（默认）
          --dry-run                               只显示计划，不修改文件

        示例：
          FileSync.exe --add proj --left D:\work\proj --right sftp://me:pass@srv/home/me/proj --direction two-way --exclude "*.tmp,node_modules/"
          FileSync.exe --sync proj
          FileSync.exe --sync all --dry-run

        提示：密码或路径中包含 @ : / 等字符时，需在 sftp:// 地址中进行 URL 编码。
        """;

    private static readonly HashSet<string> ValueLessOptions = new(StringComparer.OrdinalIgnoreCase)
    {
        "help", "h", "list", "dry-run", "version", "keep-extra", "delete-extra", "verbose"
    };

    public static int Run(string[] args)
    {
        var options = new List<(string Name, string? Value)>();

        for (var i = 0; i < args.Length; i++)
        {
            var raw = args[i];
            if (!raw.StartsWith('-'))
            {
                Console.Error.WriteLine($"无法识别的参数：{raw}");
                Console.WriteLine(UsageText);
                return 2;
            }

            var name = raw.TrimStart('-');
            string? value = null;
            var equals = name.IndexOf('=');
            if (equals >= 0)
            {
                value = name[(equals + 1)..];
                name = name[..equals];
            }
            else if (!ValueLessOptions.Contains(name) && i + 1 < args.Length && !args[i + 1].StartsWith('-'))
            {
                value = args[++i];
            }

            options.Add((name, value));
        }

        string? Get(string name) => options
            .LastOrDefault(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase)).Value;

        bool Has(string name) => options
            .Any(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase));

        IEnumerable<string> GetAll(string name) => options
            .Where(o => string.Equals(o.Name, name, StringComparison.OrdinalIgnoreCase))
            .Select(o => o.Value)
            .Where(v => !string.IsNullOrEmpty(v))
            .Select(v => v!);

        if (Has("help") || Has("h"))
        {
            Console.WriteLine(UsageText);
            return 0;
        }

        if (Has("version"))
        {
            var version = typeof(CliRunner).Assembly.GetName().Version;
            Console.WriteLine($"FileSync {version}");
            return 0;
        }

        var store = new ConfigStore();
        store.Load();

        if (Get("config-dir") is { } directory)
        {
            try
            {
                store.SetConfigDirectory(directory);
                Console.WriteLine($"配置目录已设置为：{store.ConfigDirectory}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"设置配置目录失败：{ex.Message}");
                return 1;
            }
        }

        if (Has("list"))
        {
            return ListConfigs(store);
        }

        if (Get("show") is { } showName)
        {
            return ShowConfig(store, showName);
        }

        if (Get("import") is { } importPath)
        {
            try
            {
                var summary = store.AddExistingFile(importPath);
                Console.WriteLine($"已添加配置：{summary.Name}");
                Console.WriteLine($"    文件：{summary.Path}");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"添加失败：{ex.Message}");
                return 1;
            }
        }

        if (Get("add") is { } addName)
        {
            return AddConfig(store, addName, Get, Has, GetAll);
        }

        if (Get("set") is { } setName)
        {
            return SetConfig(store, setName, Get, Has, GetAll);
        }

        if (Get("remove") is { } removeName)
        {
            try
            {
                store.Delete(removeName);
                Console.WriteLine($"已从列表移除：{removeName}（配置文件保留在原位置）");
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"移除失败：{ex.Message}");
                return 1;
            }
        }

        if (Get("sync") is { } syncTarget)
        {
            return SyncAsync(store, syncTarget, Has("dry-run")).GetAwaiter().GetResult();
        }

        Console.WriteLine(UsageText);
        return 2;
    }

    private static int ListConfigs(ConfigStore store)
    {
        var configs = store.LoadAll(out var warnings);
        Console.WriteLine($"索引文件：{ConfigStore.IndexFile}");

        if (configs.Count == 0)
        {
            Console.WriteLine("（索引表中没有任何配置）");
        }

        foreach (var config in configs)
        {
            Console.WriteLine();
            Console.WriteLine(config.Name);
            Console.WriteLine($"    创建时间：{config.CreatedText}");
            Console.WriteLine($"    修改时间：{config.ModifiedText}");
            Console.WriteLine($"    方向：{SyncText.Direction(config.Config.Direction)}");
            Console.WriteLine($"    ① 端：{config.Config.Left.Describe()}");
            Console.WriteLine($"    ② 端：{config.Config.Right.Describe()}");
            Console.WriteLine($"    ① 过滤：{FormatExcludes(config.Config.Left.Excludes)}");
            Console.WriteLine($"    ② 过滤：{FormatExcludes(config.Config.Right.Excludes)}");
        }

        foreach (var warning in warnings)
        {
            Console.Error.WriteLine("警告：" + warning);
        }

        return 0;
    }

    private static int ShowConfig(ConfigStore store, string name)
    {
        try
        {
            var summary = store.LoadAll(out _)
                .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
            if (summary is null)
            {
                Console.Error.WriteLine($"找不到配置：{name}（索引文件：{ConfigStore.IndexFile}）");
                return 1;
            }

            Console.WriteLine(File.ReadAllText(summary.Path));
            return 0;
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }
    }

    private static int AddConfig(
        ConfigStore store,
        string name,
        Func<string, string?> get,
        Func<string, bool> has,
        Func<string, IEnumerable<string>> getAll)
    {
        if (store.Exists(name))
        {
            Console.Error.WriteLine($"配置已存在：{name}，请使用 --set 修改");
            return 1;
        }

        var config = SyncConfig.CreateDefault(name);
        if (!ApplyOptions(config, get, has, getAll, out var error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        try
        {
            store.Save(config);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"保存失败：{ex.Message}");
            return 1;
        }

        Console.WriteLine($"已创建配置：{store.PathFor(config.Name)}");
        return 0;
    }

    private static int SetConfig(
        ConfigStore store,
        string name,
        Func<string, string?> get,
        Func<string, bool> has,
        Func<string, IEnumerable<string>> getAll)
    {
        SyncConfig config;
        try
        {
            config = store.Load(name);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine(ex.Message);
            return 1;
        }

        if (!ApplyOptions(config, get, has, getAll, out var error))
        {
            Console.Error.WriteLine(error);
            return 2;
        }

        if (get("name") is { } newName && !string.IsNullOrWhiteSpace(newName))
        {
            config.Name = newName.Trim();
        }

        try
        {
            store.Save(config, name);
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine($"保存失败：{ex.Message}");
            return 1;
        }

        Console.WriteLine($"已更新配置：{config.Name}");
        return 0;
    }

    private static bool ApplyOptions(
        SyncConfig config,
        Func<string, string?> get,
        Func<string, bool> has,
        Func<string, IEnumerable<string>> getAll,
        out string error)
    {
        error = string.Empty;

        if (get("left") is { } left)
        {
            config.Left = ParseEndpoint(left);
        }

        if (get("right") is { } right)
        {
            config.Right = ParseEndpoint(right);
        }

        if (get("left-key") is { } leftKey)
        {
            config.Left.PrivateKeyPath = leftKey;
        }

        if (get("left-key-pass") is { } leftKeyPass)
        {
            config.Left.PrivateKeyPassphrase = leftKeyPass;
        }

        if (get("right-key") is { } rightKey)
        {
            config.Right.PrivateKeyPath = rightKey;
        }

        if (get("right-key-pass") is { } rightKeyPass)
        {
            config.Right.PrivateKeyPassphrase = rightKeyPass;
        }

        if (get("direction") is { } directionText)
        {
            var direction = ParseDirection(directionText);
            if (direction is null)
            {
                error = $"无法识别的同步方向：{directionText}";
                return false;
            }

            config.Direction = direction.Value;
        }

        var excludes = getAll("exclude")
            .SelectMany(v => v.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries))
            .Select(v => v.Trim())
            .Where(v => v.Length > 0)
            .ToList();
        if (excludes.Count > 0)
        {
            config.Left.Excludes = new List<string>(excludes);
            config.Right.Excludes = new List<string>(excludes);
        }

        if (has("keep-extra"))
        {
            config.MirrorDeleteExtraneous = false;
        }

        if (has("delete-extra"))
        {
            config.MirrorDeleteExtraneous = true;
        }

        if (config.Left.Type == EndpointType.Local && string.IsNullOrWhiteSpace(config.Left.Root))
        {
            error = "缺少 --left（① 端本地路径或 sftp:// 地址）";
            return false;
        }

        if (config.Right.Type == EndpointType.Local && string.IsNullOrWhiteSpace(config.Right.Root))
        {
            error = "缺少 --right（② 端本地路径或 sftp:// 地址）";
            return false;
        }

        return true;
    }

    private static async Task<int> SyncAsync(ConfigStore store, string target, bool dryRun)
    {
        List<SyncConfig> configs;
        if (string.Equals(target, "all", StringComparison.OrdinalIgnoreCase) || target == "*")
        {
            configs = store.LoadAll(out var warnings).Select(s => s.Config).ToList();
            foreach (var warning in warnings)
            {
                Console.Error.WriteLine("警告：" + warning);
            }

            if (configs.Count == 0)
            {
                Console.Error.WriteLine("没有可用的配置文件");
                return 1;
            }
        }
        else
        {
            try
            {
                configs = new List<SyncConfig> { store.Load(target) };
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine(ex.Message);
                return 1;
            }
        }

        var exitCode = 0;
        foreach (var config in configs)
        {
            Console.WriteLine();
            Console.WriteLine($"===== {config.Name} =====");
            try
            {
                var report = await SyncEngine.RunAsync(config, dryRun, Console.WriteLine);
                foreach (var warning in report.Warnings)
                {
                    Console.WriteLine("警告：" + warning);
                }

                foreach (var reportError in report.Errors)
                {
                    Console.Error.WriteLine("错误：" + reportError);
                }

                Console.WriteLine(report.Summary);
                if (report.Errors.Count > 0)
                {
                    exitCode = 1;
                }
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine($"同步失败：{ex.Message}");
                exitCode = 1;
            }
        }

        return exitCode;
    }

    private static EndpointConfig ParseEndpoint(string spec)
    {
        if (spec.StartsWith("sftp://", StringComparison.OrdinalIgnoreCase))
        {
            var uri = new Uri(spec);
            var userInfo = uri.UserInfo;
            var username = string.Empty;
            string? password = null;
            if (!string.IsNullOrEmpty(userInfo))
            {
                var colon = userInfo.IndexOf(':');
                if (colon >= 0)
                {
                    username = Uri.UnescapeDataString(userInfo[..colon]);
                    password = Uri.UnescapeDataString(userInfo[(colon + 1)..]);
                }
                else
                {
                    username = Uri.UnescapeDataString(userInfo);
                }
            }

            return new EndpointConfig
            {
                Type = EndpointType.Sftp,
                Host = uri.Host,
                Port = uri.Port > 0 ? uri.Port : 22,
                Username = username,
                Password = password,
                Root = string.IsNullOrEmpty(uri.AbsolutePath) ? "/" : Uri.UnescapeDataString(uri.AbsolutePath)
            };
        }

        return new EndpointConfig { Type = EndpointType.Local, Root = spec };
    }

    private static string FormatExcludes(IReadOnlyCollection<string> excludes) =>
        excludes.Count == 0 ? "无" : string.Join(", ", excludes);

    private static SyncDirection? ParseDirection(string text)
    {
        switch (text.Trim().ToLowerInvariant())
        {
            case "two-way":
            case "twoway":
            case "2way":
            case "both":
            case "bidirectional":
            case "双向":
                return SyncDirection.TwoWay;
            case "l2r":
            case "left-to-right":
            case "left2right":
            case "leftright":
            case "mirror-left":
            case "左到右":
            case "①到②":
                return SyncDirection.MirrorLeftToRight;
            case "r2l":
            case "right-to-left":
            case "right2left":
            case "mirror-right":
            case "右到左":
            case "②到①":
                return SyncDirection.MirrorRightToLeft;
            default:
                return null;
        }
    }
}