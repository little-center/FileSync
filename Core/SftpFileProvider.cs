using System.IO;
using Renci.SshNet;
using Renci.SshNet.Common;

namespace FileSync.Core;

public sealed class SftpFileProvider : IFileProvider
{
    private readonly SftpClient _client;
    private readonly string _root;
    private readonly string _label;
    private readonly object _gate = new();

    public SftpFileProvider(EndpointConfig config)
    {
        _root = NormalizeRoot(config.Root);
        var port = config.Port <= 0 ? 22 : config.Port;
        _label = $"SFTP {config.Username}@{config.Host}:{port}{_root}";
        _client = CreateClient(config);
        _client.Connect();
    }

    /// <summary>按配置创建（未连接的）SFTP 客户端，供连接测试与远程浏览复用。</summary>
    public static SftpClient CreateClient(EndpointConfig config)
    {
        if (string.IsNullOrWhiteSpace(config.Host))
        {
            throw new ArgumentException("SFTP 主机不能为空");
        }

        if (string.IsNullOrWhiteSpace(config.Username))
        {
            throw new ArgumentException("SFTP 用户名不能为空");
        }

        var methods = new List<AuthenticationMethod>();
        if (!string.IsNullOrWhiteSpace(config.PrivateKeyPath))
        {
            var key = string.IsNullOrEmpty(config.PrivateKeyPassphrase)
                ? new PrivateKeyFile(config.PrivateKeyPath)
                : new PrivateKeyFile(config.PrivateKeyPath, config.PrivateKeyPassphrase);
            methods.Add(new PrivateKeyAuthenticationMethod(config.Username, key));
        }

        if (!string.IsNullOrEmpty(config.Password))
        {
            methods.Add(new PasswordAuthenticationMethod(config.Username, config.Password));
        }

        if (methods.Count == 0)
        {
            throw new ArgumentException("SFTP 需要密码或私钥文件");
        }

        var port = config.Port <= 0 ? 22 : config.Port;
        var connectionInfo = new ConnectionInfo(config.Host, port, config.Username, methods.ToArray())
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        return new SftpClient(connectionInfo) { OperationTimeout = TimeSpan.FromSeconds(120) };
    }

    /// <summary>把用户输入的远程路径规范化为以 / 开头、不以 / 结尾的形式。</summary>
    public static string NormalizeRoot(string? root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            return "/";
        }

        var text = root.Replace('\\', '/').Trim();
        if (!text.StartsWith('/'))
        {
            text = "/" + text;
        }

        return text.Length > 1 ? text.TrimEnd('/') : text;
    }

    public List<string> Warnings { get; } = new();

    public string Describe() => _label;

    public Task EnsureRootAsync(CancellationToken ct = default)
    {
        lock (_gate)
        {
            EnsureRemoteDirectory(_root);
        }

        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FileEntry>> EnumerateAsync(PathFilter filter, CancellationToken ct = default)
    {
        var entries = new List<FileEntry>();
        var pending = new Stack<string>();
        pending.Push(string.Empty);

        lock (_gate)
        {
            while (pending.Count > 0)
            {
                ct.ThrowIfCancellationRequested();
                var relative = pending.Pop();

                var children = new List<Renci.SshNet.Sftp.ISftpFile>();
                try
                {
                    foreach (var item in _client.ListDirectory(Remote(relative)))
                    {
                        children.Add(item);
                    }
                }
                catch (SshException ex)
                {
                    Warnings.Add($"{_label}：无法读取目录 {DescribePath(relative)}（{ex.Message}）");
                    continue;
                }

                foreach (var item in children)
                {
                    if (item.Name == "." || item.Name == "..")
                    {
                        continue;
                    }

                    var childRelative = relative.Length == 0 ? item.Name : relative + "/" + item.Name;
                    var isDirectory = item.IsDirectory;
                    if (filter.IsIgnored(childRelative, isDirectory))
                    {
                        continue;
                    }

                    var lastWrite = item.Attributes.LastWriteTimeUtc;
                    entries.Add(new FileEntry(childRelative, isDirectory, isDirectory ? 0 : item.Attributes.Size, lastWrite));

                    if (isDirectory)
                    {
                        pending.Push(childRelative);
                    }
                }
            }
        }

        return Task.FromResult<IReadOnlyList<FileEntry>>(entries);
    }

    public Task<Stream> OpenReadAsync(string relativePath, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult<Stream>(_client.OpenRead(Remote(relativePath)));
        }
    }

    public Task WriteAsync(string relativePath, Stream source, DateTime lastWriteUtc, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var path = Remote(relativePath);
            var index = relativePath.LastIndexOf('/');
            lock (_gate)
            {
                EnsureRemoteDirectory(index < 0 ? _root : Remote(relativePath[..index]));
                _client.UploadFile(source, path, true);

                try
                {
                    var attributes = _client.GetAttributes(path);
                    attributes.LastWriteTimeUtc = lastWriteUtc;
                    _client.SetAttributes(path, attributes);
                }
                catch (SshException)
                {
                    // 部分服务器不允许修改时间，忽略即可
                }
            }
        }, ct);
    }

    public Task DeleteFileAsync(string relativePath, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            lock (_gate)
            {
                _client.DeleteFile(Remote(relativePath));
            }
        }, ct);
    }

    public Task DeleteDirectoryAsync(string relativePath, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            lock (_gate)
            {
                _client.DeleteDirectory(Remote(relativePath));
            }
        }, ct);
    }

    public Task CreateDirectoryAsync(string relativePath, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            lock (_gate)
            {
                EnsureRemoteDirectory(Remote(relativePath));
            }
        }, ct);
    }

    public void Dispose()
    {
        try
        {
            if (_client.IsConnected)
            {
                _client.Disconnect();
            }
        }
        catch (SshException)
        {
        }

        _client.Dispose();
    }

    private void EnsureRemoteDirectory(string absolutePath)
    {
        if (string.IsNullOrEmpty(absolutePath) || absolutePath == "/")
        {
            return;
        }

        var current = string.Empty;
        foreach (var part in absolutePath.Trim('/').Split('/'))
        {
            if (part.Length == 0)
            {
                continue;
            }

            current += "/" + part;
            if (!_client.Exists(current))
            {
                _client.CreateDirectory(current);
            }
        }
    }

    private string Remote(string relativePath)
    {
        if (_root == "/")
        {
            return relativePath.Length == 0 ? "/" : "/" + relativePath;
        }

        return relativePath.Length == 0 ? _root : _root + "/" + relativePath;
    }

    private static string DescribePath(string relativePath) => relativePath.Length == 0 ? "." : relativePath;
}