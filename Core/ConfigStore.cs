using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FileSync.Core;

public sealed class AppSettings
{
    /// <summary>新建配置文件时的存放目录。</summary>
    public string ConfigDirectory { get; set; } = string.Empty;

    /// <summary>上一次在界面中选中的配置名称，便于下次启动直接定位。</summary>
    public string? LastConfigName { get; set; }

    /// <summary>上次关闭时的窗口宽度，0 表示尚未记录。</summary>
    public double WindowWidth { get; set; }

    /// <summary>上次关闭时的窗口高度，0 表示尚未记录。</summary>
    public double WindowHeight { get; set; }

    /// <summary>界面语言：zh-CN、en-US、ja-JP、ko-KR 或 de-DE。</summary>
    public string Language { get; set; } = "zh-CN";

    /// <summary>配置列表的宽度，0 表示尚未记录。</summary>
    public double ConfigListWidth { get; set; }
}

public sealed class ConfigIndexEntry
{
    public string Name { get; set; } = string.Empty;

    public string Path { get; set; } = string.Empty;

    public DateTime CreatedUtc { get; set; }

    public DateTime ModifiedUtc { get; set; }
}

internal sealed class ConfigIndexFile
{
    public List<ConfigIndexEntry> Entries { get; set; } = new();
}

public sealed class ConfigSummary
{
    public required string Name { get; init; }

    public required string Path { get; init; }

    public DateTime CreatedUtc { get; init; }

    public DateTime ModifiedUtc { get; init; }

    public required SyncConfig Config { get; init; }

    public string ModifiedText => ModifiedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");

    public string CreatedText => CreatedUtc == default
        ? "-"
        : CreatedUtc.ToLocalTime().ToString("yyyy-MM-dd HH:mm");
}

/// <summary>
/// 配置文件索引与应用设置。
/// 索引表（configs.index.json）与应用设置（FileSync.settings.json）默认与程序放在同一目录，首次使用时自动生成；
/// 可通过启动参数改为 %APPDATA%\FileSync 或任意指定目录。
/// 未指定目录且程序目录不可写（例如安装在 Program Files）时，自动回退到 %APPDATA%\FileSync。
/// </summary>
public sealed class ConfigStore
{
    private static readonly Regex CopySuffixPattern =
        new(@"^(?<base>.+?) 副本(?: \d+)?$", RegexOptions.Compiled);

    private static string? _appDirectory;
    private readonly List<ConfigIndexEntry> _index = new();

    public static string AppDirectory
    {
        get
        {
            _appDirectory ??= ResolveAppDirectory();
            return _appDirectory;
        }
    }

    public static string AppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FileSync");

    /// <summary>把数据目录切到 %APPDATA%\FileSync。</summary>
    public static void UseAppDataDirectory() => UseDirectory(AppDataDirectory);

    /// <summary>把数据目录切到指定路径。</summary>
    public static void UseDirectory(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("数据目录不能为空");
        }

        var full = Path.GetFullPath(directory);
        Directory.CreateDirectory(full);
        _appDirectory = full;
    }

    public static string IndexFile => Path.Combine(AppDirectory, "configs.index.json");

    public static string SettingsFile => Path.Combine(AppDirectory, "FileSync.settings.json");

    /// <summary>日志目录，与配置文件索引位于同一目录下。</summary>
    public static string LogDirectory => Path.Combine(AppDirectory, "logs");

    public static string DefaultConfigDirectory => Path.Combine(AppDirectory, "configs");

    public AppSettings Settings { get; private set; } = new();

    public string ConfigDirectory => Settings.ConfigDirectory;

    public void Load()
    {
        Directory.CreateDirectory(AppDirectory);
        try
        {
            Directory.CreateDirectory(LogDirectory);
        }
        catch (Exception)
        {
            // 日志目录不可创建时不影响主流程，写日志时再尝试
        }

        try
        {
            Settings = ReadJson<AppSettings>(SettingsFile) ?? new AppSettings();
        }
        catch (Exception)
        {
            Settings = new AppSettings();
        }

        if (string.IsNullOrWhiteSpace(Settings.ConfigDirectory))
        {
            Settings.ConfigDirectory = DefaultConfigDirectory;
        }

        try
        {
            Directory.CreateDirectory(Settings.ConfigDirectory);
        }
        catch (Exception)
        {
            Settings.ConfigDirectory = DefaultConfigDirectory;
            Directory.CreateDirectory(Settings.ConfigDirectory);
        }

        _index.Clear();
        try
        {
            var file = ReadJson<ConfigIndexFile>(IndexFile);
            if (file?.Entries is { Count: > 0 })
            {
                _index.AddRange(file.Entries);
            }
        }
        catch (Exception)
        {
            // 索引损坏时按空表处理，后续同步重建
        }
    }

    public void SaveSettings()
    {
        try
        {
            Directory.CreateDirectory(AppDirectory);
            File.WriteAllText(SettingsFile, JsonSerializer.Serialize(Settings, AppJson.Options));
        }
        catch (Exception)
        {
            // 设置写失败不影响主流程
        }
    }

    public void SetConfigDirectory(string directory)
    {
        Settings.ConfigDirectory = Path.GetFullPath(directory);
        Directory.CreateDirectory(Settings.ConfigDirectory);
        SaveSettings();
    }

    /// <summary>
    /// 从索引表读取配置列表：剔除已不存在的条目、刷新修改时间、纠正改过名的条目，并回写索引。
    /// </summary>
    public IReadOnlyList<ConfigSummary> LoadAll(out List<string> warnings)
    {
        warnings = new List<string>();
        var result = new List<ConfigSummary>();
        var kept = new List<ConfigIndexEntry>();
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var changed = false;

        foreach (var entry in _index.ToList())
        {
            var fullPath = string.Empty;
            try
            {
                fullPath = Path.GetFullPath(entry.Path);
            }
            catch (Exception)
            {
            }

            if (fullPath.Length == 0 || !File.Exists(fullPath))
            {
                warnings.Add($"配置已不存在，已从索引移除：{entry.Name}（{entry.Path}）");
                changed = true;
                continue;
            }

            if (!paths.Add(fullPath))
            {
                warnings.Add($"索引中存在重复路径，已忽略：{fullPath}");
                changed = true;
                continue;
            }

            SyncConfig? config;
            try
            {
                config = ReadJson<SyncConfig>(fullPath);
            }
            catch (Exception ex)
            {
                warnings.Add($"{Path.GetFileName(fullPath)} 读取失败：{ex.Message}");
                kept.Add(entry);
                continue;
            }

            if (config is null)
            {
                warnings.Add($"{Path.GetFileName(fullPath)} 内容为空，已跳过");
                kept.Add(entry);
                continue;
            }

            config.Normalize();

            var name = string.IsNullOrWhiteSpace(config.Name)
                ? Path.GetFileNameWithoutExtension(fullPath)
                : config.Name.Trim();

            if (!names.Add(name))
            {
                warnings.Add($"配置名称重复：{name}（{fullPath}），该条目已忽略");
                changed = true;
                continue;
            }

            if (!string.Equals(entry.Name, name, StringComparison.Ordinal))
            {
                entry.Name = name;
                changed = true;
            }

            if (!string.Equals(entry.Path, fullPath, StringComparison.Ordinal))
            {
                entry.Path = fullPath;
                changed = true;
            }

            var modified = File.GetLastWriteTimeUtc(fullPath);
            if (modified != entry.ModifiedUtc)
            {
                entry.ModifiedUtc = modified;
                changed = true;
            }

            if (entry.CreatedUtc == default)
            {
                entry.CreatedUtc = File.GetCreationTimeUtc(fullPath);
                changed = true;
            }

            kept.Add(entry);
            result.Add(new ConfigSummary
            {
                Name = name,
                Path = fullPath,
                CreatedUtc = entry.CreatedUtc,
                ModifiedUtc = modified,
                Config = config
            });
        }

        if (changed || kept.Count != _index.Count)
        {
            _index.Clear();
            _index.AddRange(kept);
            SaveIndex();
        }

        return result;
    }

    public SyncConfig Load(string name)
    {
        var summary = LoadAll(out _)
            .FirstOrDefault(s => string.Equals(s.Name, name, StringComparison.OrdinalIgnoreCase));
        if (summary is null)
        {
            throw new FileNotFoundException($"找不到配置：{name}（索引文件：{IndexFile}）");
        }

        return summary.Config;
    }

    /// <summary>把一个已存在的配置文件登记到索引表（不改动文件内容）。</summary>
    public ConfigSummary AddExistingFile(string filePath)
    {
        var fullPath = Path.GetFullPath(filePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException($"配置文件不存在：{fullPath}");
        }

        var config = ReadJson<SyncConfig>(fullPath)
                     ?? throw new InvalidDataException($"配置文件内容为空：{fullPath}");
        config.Normalize();
        var name = string.IsNullOrWhiteSpace(config.Name)
            ? Path.GetFileNameWithoutExtension(fullPath)
            : config.Name.Trim();

        var conflict = _index.FirstOrDefault(e =>
            string.Equals(e.Name, name, StringComparison.OrdinalIgnoreCase) && !SamePath(e.Path, fullPath));
        if (conflict is not null)
        {
            throw new InvalidOperationException($"已存在同名配置“{name}”（{conflict.Path}）");
        }

        var entry = _index.FirstOrDefault(e => SamePath(e.Path, fullPath));
        var modified = File.GetLastWriteTimeUtc(fullPath);
        var created = File.GetCreationTimeUtc(fullPath);
        if (entry is null)
        {
            entry = new ConfigIndexEntry
            {
                Name = name,
                Path = fullPath,
                CreatedUtc = created,
                ModifiedUtc = modified
            };
            _index.Add(entry);
        }
        else
        {
            entry.Name = name;
            entry.ModifiedUtc = modified;
            if (entry.CreatedUtc == default)
            {
                entry.CreatedUtc = created;
            }
        }

        SaveIndex();
        return new ConfigSummary
        {
            Name = name,
            Path = fullPath,
            CreatedUtc = entry.CreatedUtc,
            ModifiedUtc = modified,
            Config = config
        };
    }

    /// <summary>扫描文件夹下所有配置文件并登记到索引表。</summary>
    public int AddFolder(string folder, out List<string> warnings)
    {
        warnings = new List<string>();
        if (!Directory.Exists(folder))
        {
            throw new DirectoryNotFoundException($"文件夹不存在：{folder}");
        }

        var added = 0;
        foreach (var file in Directory.GetFiles(folder, "*.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (SamePath(file, IndexFile) || SamePath(file, SettingsFile))
            {
                continue;
            }

            try
            {
                AddExistingFile(file);
                added++;
            }
            catch (Exception ex)
            {
                warnings.Add($"{Path.GetFileName(file)}：{ex.Message}");
            }
        }

        return added;
    }

    /// <summary>
    /// 保存配置并更新索引。previousName 用于重命名场景：文件会以新名称保存在原目录下，旧文件与旧条目被移除。
    /// targetDirectory 仅在新建配置时生效，用于指定配置文件的存放目录。
    /// </summary>
    public void Save(SyncConfig config, string? previousName = null, string? targetDirectory = null)
    {
        if (string.IsNullOrWhiteSpace(config.Name))
        {
            throw new ArgumentException("配置名称不能为空");
        }

        var name = config.Name.Trim();
        config.Name = name;
        config.Normalize();

        var entry = FindEntry(previousName) ?? FindEntry(name);
        string path;
        string? oldFilePath = null;

        if (entry is not null)
        {
            path = entry.Path;
            if (!string.IsNullOrWhiteSpace(previousName) &&
                !string.Equals(previousName.Trim(), name, StringComparison.OrdinalIgnoreCase))
            {
                var directory = Path.GetDirectoryName(path);
                if (string.IsNullOrEmpty(directory))
                {
                    directory = ConfigDirectory;
                }

                var newPath = Path.Combine(directory, SafeFileName(name) + ".json");
                if (!SamePath(newPath, path))
                {
                    oldFilePath = path;
                    path = newPath;
                }
            }
        }
        else
        {
            var directory = string.IsNullOrWhiteSpace(targetDirectory)
                ? ConfigDirectory
                : Path.GetFullPath(targetDirectory);
            Directory.CreateDirectory(directory);
            path = Path.Combine(directory, SafeFileName(name) + ".json");
        }

        var directoryPath = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directoryPath))
        {
            Directory.CreateDirectory(directoryPath);
        }

        File.WriteAllText(path, JsonSerializer.Serialize(config, AppJson.Options));

        if (oldFilePath is not null && File.Exists(oldFilePath))
        {
            File.Delete(oldFilePath);
        }

        if (entry is not null)
        {
            _index.Remove(entry);
        }

        _index.RemoveAll(e => SamePath(e.Path, path));
        var fullPath = Path.GetFullPath(path);
        _index.Add(new ConfigIndexEntry
        {
            Name = name,
            Path = fullPath,
            CreatedUtc = entry is not null && entry.CreatedUtc != default
                ? entry.CreatedUtc
                : File.GetCreationTimeUtc(fullPath),
            ModifiedUtc = File.GetLastWriteTimeUtc(fullPath)
        });
        SaveIndex();
    }

    /// <summary>
    /// 复制指定配置为新配置：内容与磁盘上的配置文件一致，名称自动追加「副本」序号，
    /// 新条目插入到源配置在列表中的位置之后。
    /// </summary>
    public ConfigSummary Duplicate(string name)
    {
        var entry = FindEntry(name)
                    ?? throw new FileNotFoundException($"找不到配置：{name}");

        var config = ReadJson<SyncConfig>(entry.Path)
                     ?? throw new InvalidDataException($"配置文件内容为空：{entry.Path}");
        config.Normalize();

        var directory = Path.GetDirectoryName(entry.Path);
        if (string.IsNullOrEmpty(directory))
        {
            directory = ConfigDirectory;
        }

        var newName = BuildCopyName(entry.Name, directory);
        var newPath = Path.Combine(directory, SafeFileName(newName) + ".json");
        config.Name = newName;
        File.WriteAllText(newPath, JsonSerializer.Serialize(config, AppJson.Options));

        var fullPath = Path.GetFullPath(newPath);
        var copy = new ConfigIndexEntry
        {
            Name = newName,
            Path = fullPath,
            CreatedUtc = File.GetCreationTimeUtc(fullPath),
            ModifiedUtc = File.GetLastWriteTimeUtc(fullPath)
        };

        var position = _index.FindIndex(e => ReferenceEquals(e, entry));
        if (position < 0)
        {
            _index.Add(copy);
        }
        else
        {
            // 紧跟源配置及其已有副本，避免重复复制时新副本反序插到最前面
            var baseName = BaseNameOf(entry.Name);
            var next = position + 1;
            while (next < _index.Count && SameBaseName(_index[next].Name, baseName))
            {
                next++;
            }

            _index.Insert(next, copy);
        }

        SaveIndex();

        return new ConfigSummary
        {
            Name = newName,
            Path = fullPath,
            CreatedUtc = copy.CreatedUtc,
            ModifiedUtc = copy.ModifiedUtc,
            Config = config
        };
    }

    /// <summary>生成不冲突的副本名称：「名称 副本」「名称 副本 2」……</summary>
    private string BuildCopyName(string name, string directory)
    {
        var baseName = BaseNameOf(name);
        var candidate = $"{baseName} 副本";
        var suffix = 2;
        while (_index.Any(e => string.Equals(e.Name, candidate, StringComparison.OrdinalIgnoreCase)) ||
               File.Exists(Path.Combine(directory, SafeFileName(candidate) + ".json")))
        {
            candidate = $"{baseName} 副本 {suffix++}";
        }

        return candidate;
    }

    /// <summary>去掉名称末尾的「副本」标记，得到复制来源的基名。</summary>
    private static string BaseNameOf(string name)
    {
        var match = CopySuffixPattern.Match(name);
        return match.Success ? match.Groups["base"].Value : name;
    }

    private static bool SameBaseName(string candidate, string baseName)
    {
        var match = CopySuffixPattern.Match(candidate);
        return match.Success &&
               string.Equals(match.Groups["base"].Value, baseName, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// 从索引表中移除配置，不删除磁盘上的配置文件，之后仍可通过导入重新登记。
    /// </summary>
    public void Delete(string name)
    {
        var entry = FindEntry(name);
        if (entry is null)
        {
            return;
        }

        _index.Remove(entry);
        SaveIndex();
    }

    public bool Exists(string name) =>
        FindEntry(name) is not null || File.Exists(PathFor(name));

    public string PathFor(string name) => Path.Combine(ConfigDirectory, SafeFileName(name) + ".json");

    private ConfigIndexEntry? FindEntry(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return null;
        }

        return _index.FirstOrDefault(e => string.Equals(e.Name, name.Trim(), StringComparison.OrdinalIgnoreCase));
    }

    private void SaveIndex()
    {
        try
        {
            Directory.CreateDirectory(AppDirectory);
            File.WriteAllText(IndexFile, JsonSerializer.Serialize(new ConfigIndexFile { Entries = _index }, AppJson.Options));
        }
        catch (Exception)
        {
            // 索引写失败时保留内存状态，避免中断当前操作
        }
    }

    private static T? ReadJson<T>(string path) where T : class =>
        JsonSerializer.Deserialize<T>(File.ReadAllText(path), AppJson.Options);

    private static bool SamePath(string a, string b)
    {
        try
        {
            return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static string SafeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var characters = name.Trim().Select(c => invalid.Contains(c) ? '_' : c).ToArray();
        var result = new string(characters);
        return result.Length == 0 ? "config" : result;
    }

    private static string ResolveAppDirectory()
    {
        var baseDirectory = AppContext.BaseDirectory;
        try
        {
            var probe = Path.Combine(baseDirectory, ".write-test");
            File.WriteAllText(probe, "probe");
            File.Delete(probe);
            return baseDirectory;
        }
        catch (Exception)
        {
            var fallback = AppDataDirectory;
            Directory.CreateDirectory(fallback);
            return fallback;
        }
    }
}