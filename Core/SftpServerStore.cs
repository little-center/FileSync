using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileSync.Core;

/// <summary>已保存的 SFTP 服务端参数；密码与私钥密码与配置文件一样经 DPAPI 加密后落盘。</summary>
public sealed class SftpServerEntry
{
    public string Host { get; set; } = string.Empty;

    public int Port { get; set; } = 22;

    public string Username { get; set; } = string.Empty;

    /// <summary>SFTP 登录密码，落盘时经 DPAPI 加密，内存中保持明文。</summary>
    [JsonConverter(typeof(EncryptedStringConverter))]
    public string? Password { get; set; }

    public string? PrivateKeyPath { get; set; }

    /// <summary>私钥密码，落盘时经 DPAPI 加密，内存中保持明文。</summary>
    [JsonConverter(typeof(EncryptedStringConverter))]
    public string? PrivateKeyPassphrase { get; set; }

    /// <summary>最近一次连接成功的时间，菜单按它从近到远排列。</summary>
    public DateTime LastUsedUtc { get; set; }

    /// <summary>菜单中显示的名称：用户名@主机。</summary>
    [JsonIgnore]
    public string Label => $"{Username}@{Host}";
}

/// <summary>
/// SFTP 服务端索引：每次连接成功后记录主机、端口、用户名、密码（密文）与私钥信息，
/// 界面的「①连接到… / ②连接到…」菜单据此快速填充并再次连接。
/// </summary>
public sealed class SftpServerStore
{
    private const string FileName = "sftp-servers.index.json";

    private sealed class IndexFile
    {
        public List<SftpServerEntry> Entries { get; set; } = new();
    }

    private readonly List<SftpServerEntry> _entries = new();

    public static string FilePath => Path.Combine(ConfigStore.AppDirectory, FileName);

    public IReadOnlyList<SftpServerEntry> Entries => _entries;

    /// <summary>读取索引；文件不存在或损坏时按空表处理。</summary>
    public void Load()
    {
        _entries.Clear();
        try
        {
            if (!File.Exists(FilePath))
            {
                return;
            }

            var file = JsonSerializer.Deserialize<IndexFile>(File.ReadAllText(FilePath), AppJson.Options);
            if (file?.Entries is not { Count: > 0 })
            {
                return;
            }

            foreach (var entry in file.Entries)
            {
                entry.Host = (entry.Host ?? string.Empty).Trim();
                entry.Username = (entry.Username ?? string.Empty).Trim();
                if (entry.Host.Length == 0 || entry.Username.Length == 0)
                {
                    continue;
                }

                if (entry.Port <= 0)
                {
                    entry.Port = 22;
                }

                if (_entries.Any(e => SameKey(e, entry.Host, entry.Port, entry.Username)))
                {
                    continue;
                }

                _entries.Add(entry);
            }
        }
        catch (Exception)
        {
            // 索引损坏时按空表处理，下次连接成功会重新写入
        }
    }

    /// <summary>记录一次成功连接的参数；同一「主机 + 端口 + 用户名」覆盖旧记录。</summary>
    public void Remember(EndpointConfig endpoint)
    {
        var host = endpoint.Host?.Trim();
        var username = endpoint.Username?.Trim();
        if (string.IsNullOrEmpty(host) || string.IsNullOrEmpty(username))
        {
            return;
        }

        var port = endpoint.Port <= 0 ? 22 : endpoint.Port;
        var entry = _entries.FirstOrDefault(e => SameKey(e, host, port, username));
        if (entry is null)
        {
            entry = new SftpServerEntry { Host = host, Port = port, Username = username };
            _entries.Add(entry);
        }

        entry.Host = host;
        entry.Port = port;
        entry.Username = username;
        entry.Password = string.IsNullOrEmpty(endpoint.Password) ? null : endpoint.Password;
        entry.PrivateKeyPath = endpoint.PrivateKeyPath;
        entry.PrivateKeyPassphrase = string.IsNullOrEmpty(endpoint.PrivateKeyPassphrase)
            ? null
            : endpoint.PrivateKeyPassphrase;
        entry.LastUsedUtc = DateTime.UtcNow;
        Save();
    }

    /// <summary>清除全部记录：删除索引文件并清空内存中的列表。</summary>
    public void Clear()
    {
        _entries.Clear();
        try
        {
            if (File.Exists(FilePath))
            {
                File.Delete(FilePath);
            }
        }
        catch (Exception)
        {
            // 文件删除失败时内存中已清空，下次连接会重新写入
        }
    }

    private void Save()
    {
        try
        {
            Directory.CreateDirectory(ConfigStore.AppDirectory);
            File.WriteAllText(FilePath,
                JsonSerializer.Serialize(new IndexFile { Entries = _entries }, AppJson.Options));
        }
        catch (Exception)
        {
            // 写入失败不影响当前连接
        }
    }

    private static bool SameKey(SftpServerEntry entry, string host, int port, string username) =>
        entry.Port == port &&
        string.Equals(entry.Host, host, StringComparison.OrdinalIgnoreCase) &&
        string.Equals(entry.Username, username, StringComparison.Ordinal);
}