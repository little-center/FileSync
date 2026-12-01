using System.IO;

namespace FileSync.Core;

public sealed class LocalFileProvider : IFileProvider
{
    private readonly string _root;

    public LocalFileProvider(string root)
    {
        if (string.IsNullOrWhiteSpace(root))
        {
            throw new ArgumentException("本地路径不能为空");
        }

        _root = Path.GetFullPath(root);
    }

    public List<string> Warnings { get; } = new();

    public string Describe() => $"本地 {_root}";

    public Task EnsureRootAsync(CancellationToken ct = default)
    {
        Directory.CreateDirectory(_root);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<FileEntry>> EnumerateAsync(PathFilter filter, CancellationToken ct = default)
    {
        var entries = new List<FileEntry>();
        var pending = new Stack<string>();
        pending.Push(string.Empty);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var relative = pending.Pop();

            string[] children;
            try
            {
                children = Directory.GetFileSystemEntries(FullPath(relative));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                Warnings.Add($"本地：无法读取目录 {DescribePath(relative)}（{ex.Message}）");
                continue;
            }

            foreach (var childPath in children)
            {
                ct.ThrowIfCancellationRequested();
                var name = Path.GetFileName(childPath);
                var childRelative = relative.Length == 0 ? name : relative + "/" + name;

                FileAttributes attributes;
                try
                {
                    attributes = File.GetAttributes(childPath);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Warnings.Add($"本地：无法读取 {childRelative}（{ex.Message}）");
                    continue;
                }

                // 跳过符号链接/联接点，避免循环
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                {
                    continue;
                }

                var isDirectory = (attributes & FileAttributes.Directory) != 0;
                if (filter.IsIgnored(childRelative, isDirectory))
                {
                    continue;
                }

                if (isDirectory)
                {
                    entries.Add(new FileEntry(childRelative, true, 0, Directory.GetLastWriteTimeUtc(childPath)));
                    pending.Push(childRelative);
                }
                else
                {
                    var info = new FileInfo(childPath);
                    entries.Add(new FileEntry(childRelative, false, info.Length, info.LastWriteTimeUtc));
                }
            }
        }

        return Task.FromResult<IReadOnlyList<FileEntry>>(entries);
    }

    public Task<Stream> OpenReadAsync(string relativePath, CancellationToken ct = default)
    {
        Stream stream = new FileStream(FullPath(relativePath), FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        return Task.FromResult(stream);
    }

    public async Task WriteAsync(string relativePath, Stream source, DateTime lastWriteUtc, CancellationToken ct = default)
    {
        var target = FullPath(relativePath);
        var directory = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        await using (var stream = new FileStream(target, FileMode.Create, FileAccess.Write, FileShare.None, 81920, true))
        {
            await source.CopyToAsync(stream, ct);
        }

        File.SetLastWriteTimeUtc(target, lastWriteUtc);
    }

    public Task DeleteFileAsync(string relativePath, CancellationToken ct = default)
    {
        File.Delete(FullPath(relativePath));
        return Task.CompletedTask;
    }

    public Task DeleteDirectoryAsync(string relativePath, CancellationToken ct = default)
    {
        // 非递归删除：只删除空目录，防止误删被过滤规则忽略的文件
        Directory.Delete(FullPath(relativePath), false);
        return Task.CompletedTask;
    }

    public Task CreateDirectoryAsync(string relativePath, CancellationToken ct = default)
    {
        Directory.CreateDirectory(FullPath(relativePath));
        return Task.CompletedTask;
    }

    public void Dispose()
    {
    }

    private string FullPath(string relativePath) =>
        relativePath.Length == 0
            ? _root
            : Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));

    private string DescribePath(string relativePath) => relativePath.Length == 0 ? "." : relativePath;
}