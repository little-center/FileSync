using System.IO;

namespace FileSync.Core;

/// <summary>
/// 同步端抽象，使本地目录与 SFTP 目录可以走同一套同步引擎。
/// </summary>
public interface IFileProvider : IDisposable
{
    string Describe();

    List<string> Warnings { get; }

    Task EnsureRootAsync(CancellationToken ct = default);

    Task<IReadOnlyList<FileEntry>> EnumerateAsync(PathFilter filter, CancellationToken ct = default);

    Task<Stream> OpenReadAsync(string relativePath, CancellationToken ct = default);

    Task WriteAsync(string relativePath, Stream source, DateTime lastWriteUtc, CancellationToken ct = default);

    Task DeleteFileAsync(string relativePath, CancellationToken ct = default);

    Task DeleteDirectoryAsync(string relativePath, CancellationToken ct = default);

    Task CreateDirectoryAsync(string relativePath, CancellationToken ct = default);
}

public static class ProviderFactory
{
    public static IFileProvider Create(EndpointConfig config) => config.Type switch
    {
        EndpointType.Local => new LocalFileProvider(config.Root),
        EndpointType.Sftp => new SftpFileProvider(config),
        _ => throw new NotSupportedException($"不支持的端点类型：{config.Type}")
    };
}