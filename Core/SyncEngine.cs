using System.Diagnostics;
using System.IO;

namespace FileSync.Core;

public enum SyncActionKind
{
    CreateDirectory,
    CopyLeftToRight,
    CopyRightToLeft,
    DeleteRight,
    DeleteLeft,

    /// <summary>双向同步中两端内容不同且修改时间相近，无法判断方向，需要用户手工处理。</summary>
    Conflict
}

public sealed record SyncAction(SyncActionKind Kind, string RelativePath, string Note = "");

/// <summary>同步计划中的一项：动作类型、相对路径，以及目标端是否已存在同名文件（复制时用于提示将被覆盖）。</summary>
public sealed record SyncPreviewItem(SyncActionKind Kind, string RelativePath, bool TargetExists);

/// <summary>同步过程中的进度：Total 小于 0 表示仍在扫描、总数未知。</summary>
public sealed record SyncProgress(string Message, int Completed, int Total);

public sealed class SyncReport
{
    public bool DryRun { get; init; }

    public List<SyncAction> Actions { get; } = new();

    public List<string> Errors { get; } = new();

    public List<string> Warnings { get; } = new();

    public int Copied { get; set; }

    public int Deleted { get; set; }

    public int DirectoriesCreated { get; set; }

    public int Conflicts { get; set; }

    /// <summary>因存在冲突而中断，未执行任何操作。</summary>
    public bool Aborted { get; set; }

    /// <summary>导致中断的冲突文件（相对路径）。</summary>
    public List<string> ConflictFiles { get; } = new();

    public TimeSpan Duration { get; set; }

    public string Summary => Aborted
        ? $"同步已中断：存在 {ConflictFiles.Count} 个冲突文件，请先处理冲突"
        : $"{(DryRun ? "试运行" : "同步完成")}：复制 {Copied} 个文件，删除 {Deleted} 个，新建目录 {DirectoriesCreated} 个，冲突 {Conflicts} 个，失败 {Errors.Count} 个，用时 {Duration.TotalSeconds:0.0} 秒";
}

public static class SyncEngine
{
    private static readonly TimeSpan MtimeTolerance = TimeSpan.FromSeconds(1);

    public static async Task<SyncReport> RunAsync(
        SyncConfig config,
        bool dryRun = false,
        Action<string>? log = null,
        IProgress<SyncProgress>? progress = null,
        CancellationToken ct = default)
    {
        var stopwatch = Stopwatch.StartNew();
        var report = new SyncReport { DryRun = dryRun };
        Validate(config);

        void Report(string message, int completed = 0, int total = -1) =>
            progress?.Report(new SyncProgress(message, completed, total));

        using var left = ProviderFactory.Create(config.Left);
        using var right = ProviderFactory.Create(config.Right);

        log?.Invoke($"① 端：{left.Describe()}");
        log?.Invoke($"② 端：{right.Describe()}");
        log?.Invoke($"方向：{SyncText.Direction(config.Direction)}");

        await left.EnsureRootAsync(ct);
        await right.EnsureRootAsync(ct);

        // ① 与 ② 各自的过滤规则合并生效，避免被任一端排除的内容经另一方向写回
        var firstFilter = new PathFilter(config.Left.Excludes);
        var secondFilter = new PathFilter(config.Right.Excludes);
        var filter = new PathFilter(config.Left.Excludes.Concat(config.Right.Excludes));
        if (filter.Count > 0)
        {
            log?.Invoke($"过滤规则 {filter.Count} 条（① {firstFilter.Count} 条，② {secondFilter.Count} 条）");
        }

        log?.Invoke("扫描 ① 端…");
        Report("正在扫描 ① 端…");
        var leftEntries = await left.EnumerateAsync(filter, ct);
        log?.Invoke($"① 端：{CountFiles(leftEntries)} 个文件，{CountDirectories(leftEntries)} 个目录");

        log?.Invoke("扫描 ② 端…");
        Report("正在扫描 ② 端…");
        var rightEntries = await right.EnumerateAsync(filter, ct);
        log?.Invoke($"② 端：{CountFiles(rightEntries)} 个文件，{CountDirectories(rightEntries)} 个目录");

        report.Warnings.AddRange(left.Warnings);
        report.Warnings.AddRange(right.Warnings);

        var plan = BuildPlan(config, leftEntries, rightEntries);
        await DropIdenticalCopiesAsync(config, plan, left, right, ct);
        report.Conflicts = plan.Conflicts.Count;

        // 存在冲突时中断整份计划，避免在无法判断方向的情况下互相覆盖
        if (plan.Conflicts.Count > 0)
        {
            report.Aborted = true;
            foreach (var conflict in plan.Conflicts)
            {
                report.ConflictFiles.Add(conflict);
                report.Errors.Add($"冲突：{conflict}（两端内容不同且修改时间相近，无法判断方向）");
                log?.Invoke($"冲突：{conflict}（两端内容不同且修改时间相近，无法判断方向，已中断同步）");
            }

            Report("存在冲突，已中断同步", 0, 0);
            report.Duration = stopwatch.Elapsed;
            return report;
        }

        log?.Invoke(
            $"计划：复制 {plan.Copies.Count} 个文件，删除 {plan.Deletes.Count} 个，新建目录 {plan.CreateLeftDirs.Count + plan.CreateRightDirs.Count} 个");

        var total = plan.Copies.Count + plan.Deletes.Count
                    + plan.CreateLeftDirs.Count + plan.CreateRightDirs.Count
                    + plan.DeleteLeftDirs.Count + plan.DeleteRightDirs.Count;
        var completed = 0;
        Report("准备同步…", 0, total);

        async Task CreateDirectoriesAsync(IFileProvider provider, IEnumerable<string> directories, string side)
        {
            foreach (var relative in directories.OrderBy(Depth))
            {
                ct.ThrowIfCancellationRequested();
                report.Actions.Add(new SyncAction(SyncActionKind.CreateDirectory, relative, side));
                log?.Invoke($"{(dryRun ? "[试运行] " : string.Empty)}新建目录 → {side}：{relative}");
                Report($"正在创建目录 → {side}：{relative}", completed, total);
                try
                {
                    if (!dryRun)
                    {
                        await provider.CreateDirectoryAsync(relative, ct);
                    }

                    report.DirectoriesCreated++;
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    Fail(report, log, $"新建目录（{side}）{relative}", ex);
                }

                completed++;
            }
        }

        async Task DeleteDirectoriesAsync(IFileProvider provider, IEnumerable<string> directories, string side)
        {
            foreach (var relative in directories.OrderByDescending(Depth))
            {
                ct.ThrowIfCancellationRequested();
                Report($"正在删除目录 → {side}：{relative}", completed, total);
                try
                {
                    if (!dryRun)
                    {
                        await provider.DeleteDirectoryAsync(relative, ct);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    report.Warnings.Add($"删除目录（{side}）{relative} 失败：{ex.Message}（目录可能非空）");
                }

                completed++;
            }
        }

        await CreateDirectoriesAsync(left, plan.CreateLeftDirs, "①");
        await CreateDirectoriesAsync(right, plan.CreateRightDirs, "②");

        foreach (var (relative, leftToRight, mtime) in plan.Copies)
        {
            ct.ThrowIfCancellationRequested();
            report.Actions.Add(new SyncAction(
                leftToRight ? SyncActionKind.CopyLeftToRight : SyncActionKind.CopyRightToLeft,
                relative));
            log?.Invoke($"{(dryRun ? "[试运行] " : string.Empty)}复制 {(leftToRight ? "① → ②" : "② → ①")}：{relative}");
            Report($"正在复制 {(leftToRight ? "① → ②" : "② → ①")}：{relative}", completed, total);
            try
            {
                if (!dryRun)
                {
                    var source = leftToRight ? left : right;
                    var target = leftToRight ? right : left;
                    await using var stream = await source.OpenReadAsync(relative, ct);
                    await target.WriteAsync(relative, stream, mtime, ct);
                }

                report.Copied++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Fail(report, log, $"复制 {relative}", ex);
            }

            completed++;
        }

        foreach (var (relative, onRight) in plan.Deletes)
        {
            ct.ThrowIfCancellationRequested();
            report.Actions.Add(new SyncAction(
                onRight ? SyncActionKind.DeleteRight : SyncActionKind.DeleteLeft,
                relative));
            log?.Invoke($"{(dryRun ? "[试运行] " : string.Empty)}删除 {(onRight ? "②" : "①")}：{relative}");
            Report($"正在删除 {(onRight ? "②" : "①")}：{relative}", completed, total);
            try
            {
                if (!dryRun)
                {
                    await (onRight ? right : left).DeleteFileAsync(relative, ct);
                }

                report.Deleted++;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                Fail(report, log, $"删除 {relative}", ex);
            }

            completed++;
        }

        await DeleteDirectoriesAsync(left, plan.DeleteLeftDirs, "①");
        await DeleteDirectoriesAsync(right, plan.DeleteRightDirs, "②");


        Report(dryRun ? "试运行完成" : "同步完成", total, total);
        report.Duration = stopwatch.Elapsed;
        return report;
    }

    /// <summary>
    /// 扫描两端并返回同步计划，不修改任何文件；用于试运行前展示即将执行的操作。
    /// </summary>
    public static async Task<IReadOnlyList<SyncPreviewItem>> PreviewAsync(
        SyncConfig config,
        CancellationToken ct = default)
    {
        Validate(config);

        using var left = ProviderFactory.Create(config.Left);
        using var right = ProviderFactory.Create(config.Right);

        await left.EnsureRootAsync(ct);
        await right.EnsureRootAsync(ct);

        var filter = new PathFilter(config.Left.Excludes.Concat(config.Right.Excludes));
        var leftEntries = await left.EnumerateAsync(filter, ct);
        var rightEntries = await right.EnumerateAsync(filter, ct);

        var leftFiles = leftEntries.Where(e => !e.IsDirectory)
            .Select(e => e.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rightFiles = rightEntries.Where(e => !e.IsDirectory)
            .Select(e => e.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var plan = BuildPlan(config, leftEntries, rightEntries);
        await DropIdenticalCopiesAsync(config, plan, left, right, ct);
        var items = new List<SyncPreviewItem>();

        foreach (var (relative, leftToRight, _) in plan.Copies)
        {
            var targetExists = leftToRight ? rightFiles.Contains(relative) : leftFiles.Contains(relative);
            items.Add(new SyncPreviewItem(
                leftToRight ? SyncActionKind.CopyLeftToRight : SyncActionKind.CopyRightToLeft,
                relative,
                targetExists));
        }

        foreach (var relative in plan.Conflicts)
        {
            items.Add(new SyncPreviewItem(SyncActionKind.Conflict, relative, true));
        }

        foreach (var (relative, onRight) in plan.Deletes)
        {
            items.Add(new SyncPreviewItem(
                onRight ? SyncActionKind.DeleteRight : SyncActionKind.DeleteLeft,
                relative,
                false));
        }

        return items.OrderBy(i => i.RelativePath, StringComparer.OrdinalIgnoreCase).ToList();
    }

    private sealed class Plan
    {
        public List<string> CreateLeftDirs { get; } = new();

        public List<string> CreateRightDirs { get; } = new();

        public List<string> DeleteLeftDirs { get; } = new();

        public List<string> DeleteRightDirs { get; } = new();

        public List<(string Relative, bool LeftToRight, DateTime Mtime)> Copies { get; } = new();

        public List<(string Relative, bool OnRight)> Deletes { get; } = new();

        public List<string> Conflicts { get; } = new();
    }

    private static Plan BuildPlan(
        SyncConfig config,
        IReadOnlyList<FileEntry> leftEntries,
        IReadOnlyList<FileEntry> rightEntries)
    {
        var plan = new Plan();

        var leftDirs = leftEntries.Where(e => e.IsDirectory).Select(e => e.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var rightDirs = rightEntries.Where(e => e.IsDirectory).Select(e => e.RelativePath)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var leftFiles = leftEntries.Where(e => !e.IsDirectory)
            .ToDictionary(e => e.RelativePath, StringComparer.OrdinalIgnoreCase);
        var rightFiles = rightEntries.Where(e => !e.IsDirectory)
            .ToDictionary(e => e.RelativePath, StringComparer.OrdinalIgnoreCase);

        var allDirs = new HashSet<string>(leftDirs, StringComparer.OrdinalIgnoreCase);
        allDirs.UnionWith(rightDirs);

        foreach (var dir in allDirs.OrderBy(Depth))
        {
            var inLeft = leftDirs.Contains(dir);
            var inRight = rightDirs.Contains(dir);

            switch (config.Direction)
            {
                case SyncDirection.TwoWay:
                    if (inLeft && !inRight)
                    {
                        plan.CreateRightDirs.Add(dir);
                    }
                    else if (!inLeft && inRight)
                    {
                        plan.CreateLeftDirs.Add(dir);
                    }

                    break;

                case SyncDirection.MirrorLeftToRight:
                    if (inLeft && !inRight)
                    {
                        plan.CreateRightDirs.Add(dir);
                    }
                    else if (!inLeft && inRight && config.MirrorDeleteExtraneous)
                    {
                        plan.DeleteRightDirs.Add(dir);
                    }

                    break;

                case SyncDirection.MirrorRightToLeft:
                    if (!inLeft && inRight)
                    {
                        plan.CreateLeftDirs.Add(dir);
                    }
                    else if (inLeft && !inRight && config.MirrorDeleteExtraneous)
                    {
                        plan.DeleteLeftDirs.Add(dir);
                    }

                    break;
            }
        }

        var allFiles = new HashSet<string>(leftFiles.Keys, StringComparer.OrdinalIgnoreCase);
        allFiles.UnionWith(rightFiles.Keys);

        foreach (var file in allFiles)
        {
            var inLeft = leftFiles.TryGetValue(file, out var leftFile);
            var inRight = rightFiles.TryGetValue(file, out var rightFile);

            switch (config.Direction)
            {
                case SyncDirection.TwoWay:
                    if (inLeft && !inRight)
                    {
                        plan.Copies.Add((file, true, leftFile!.LastWriteUtc));
                    }
                    else if (!inLeft && inRight)
                    {
                        plan.Copies.Add((file, false, rightFile!.LastWriteUtc));
                    }
                    else if (!Same(leftFile!, rightFile!))
                    {
                        if (leftFile!.LastWriteUtc > rightFile!.LastWriteUtc + MtimeTolerance)
                        {
                            plan.Copies.Add((file, true, leftFile.LastWriteUtc));
                        }
                        else if (rightFile.LastWriteUtc > leftFile.LastWriteUtc + MtimeTolerance)
                        {
                            plan.Copies.Add((file, false, rightFile.LastWriteUtc));
                        }
                        else
                        {
                            plan.Conflicts.Add(file);
                        }
                    }

                    break;

                case SyncDirection.MirrorLeftToRight:
                    if (inLeft && !inRight)
                    {
                        plan.Copies.Add((file, true, leftFile!.LastWriteUtc));
                    }
                    else if (inLeft && inRight)
                    {
                        if (!Same(leftFile!, rightFile!))
                        {
                            plan.Copies.Add((file, true, leftFile!.LastWriteUtc));
                        }
                    }
                    else if (!inLeft && inRight && config.MirrorDeleteExtraneous)
                    {
                        plan.Deletes.Add((file, true));
                    }

                    break;

                case SyncDirection.MirrorRightToLeft:
                    if (!inLeft && inRight)
                    {
                        plan.Copies.Add((file, false, rightFile!.LastWriteUtc));
                    }
                    else if (inLeft && inRight)
                    {
                        if (!Same(leftFile!, rightFile!))
                        {
                            plan.Copies.Add((file, false, rightFile!.LastWriteUtc));
                        }
                    }
                    else if (inLeft && !inRight && config.MirrorDeleteExtraneous)
                    {
                        plan.Deletes.Add((file, false));
                    }

                    break;
            }
        }

        return plan;
    }

    /// <summary>
    /// 双向同步时剔除两端内容完全一致的复制项：忽略修改时间，视为已同步。
    /// 任一端无法打开时无法确认内容一致，保留该项并沿用修改时间判断。
    /// </summary>
    private static async Task DropIdenticalCopiesAsync(
        SyncConfig config,
        Plan plan,
        IFileProvider left,
        IFileProvider right,
        CancellationToken ct)
    {
        if (config.Direction != SyncDirection.TwoWay || plan.Copies.Count == 0)
        {
            return;
        }

        var kept = new List<(string Relative, bool LeftToRight, DateTime Mtime)>();
        foreach (var copy in plan.Copies)
        {
            if (!await ContentsEqualAsync(left, right, copy.Relative, ct))
            {
                kept.Add(copy);
            }
        }

        plan.Copies.Clear();
        plan.Copies.AddRange(kept);
    }

    /// <summary>逐块比较两端同一文件的内容；任一端读取失败时返回 false（按不同处理）。</summary>
    private static async Task<bool> ContentsEqualAsync(
        IFileProvider left,
        IFileProvider right,
        string relativePath,
        CancellationToken ct)
    {
        const int BufferSize = 64 * 1024;
        try
        {
            await using var leftStream = await left.OpenReadAsync(relativePath, ct);
            await using var rightStream = await right.OpenReadAsync(relativePath, ct);
            var leftBuffer = new byte[BufferSize];
            var rightBuffer = new byte[BufferSize];

            while (true)
            {
                var leftRead = await ReadFullAsync(leftStream, leftBuffer, ct);
                var rightRead = await ReadFullAsync(rightStream, rightBuffer, ct);
                if (leftRead != rightRead)
                {
                    return false;
                }

                if (leftRead == 0)
                {
                    return true;
                }

                if (!leftBuffer.AsSpan(0, leftRead).SequenceEqual(rightBuffer.AsSpan(0, rightRead)))
                {
                    return false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static async Task<int> ReadFullAsync(Stream stream, byte[] buffer, CancellationToken ct)
    {
        var total = 0;
        while (total < buffer.Length)
        {
            var read = await stream.ReadAsync(buffer.AsMemory(total, buffer.Length - total), ct);
            if (read == 0)
            {
                break;
            }

            total += read;
        }

        return total;
    }

    private static bool Same(FileEntry a, FileEntry b) =>
        a.Length == b.Length && (a.LastWriteUtc - b.LastWriteUtc).Duration() <= MtimeTolerance;

    private static int Depth(string relativePath) => relativePath.Count(c => c == '/');

    private static int CountFiles(IReadOnlyList<FileEntry> entries) => entries.Count(e => !e.IsDirectory);

    private static int CountDirectories(IReadOnlyList<FileEntry> entries) => entries.Count(e => e.IsDirectory);

    private static void Fail(SyncReport report, Action<string>? log, string what, Exception ex)
    {
        report.Errors.Add($"{what}：{ex.Message}");
        log?.Invoke($"失败：{what} - {ex.Message}");
    }

    private static void Validate(SyncConfig config)
    {
        if (config.Left is null || config.Right is null)
        {
            throw new ArgumentException("配置缺少 ① 端或 ② 端");
        }

        ValidateEndpoint(config.Left, "① 端");
        ValidateEndpoint(config.Right, "② 端");
    }

    private static void ValidateEndpoint(EndpointConfig endpoint, string side)
    {
        if (endpoint.Type == EndpointType.Local)
        {
            if (string.IsNullOrWhiteSpace(endpoint.Root))
            {
                throw new ArgumentException($"{side}本地路径不能为空");
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(endpoint.Host))
        {
            throw new ArgumentException($"{side} SFTP 主机不能为空");
        }

        if (string.IsNullOrWhiteSpace(endpoint.Username))
        {
            throw new ArgumentException($"{side} SFTP 用户名不能为空");
        }

        if (endpoint.Port <= 0)
        {
            endpoint.Port = 22;
        }
    }
}