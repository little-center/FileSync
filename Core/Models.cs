using System.Text.Json;
using System.Text.Json.Serialization;

namespace FileSync.Core;

public enum EndpointType
{
    Local,
    Sftp
}

public enum SyncDirection
{
    TwoWay,
    MirrorLeftToRight,
    MirrorRightToLeft
}

public sealed class EndpointConfig
{
    public EndpointType Type { get; set; } = EndpointType.Local;

    /// <summary>本地根路径，或 SFTP 上的远程根路径。</summary>
    public string Root { get; set; } = string.Empty;

    public string? Host { get; set; }
    public int Port { get; set; } = 22;
    public string? Username { get; set; }
    public string? Password { get; set; }
    public string? PrivateKeyPath { get; set; }
    public string? PrivateKeyPassphrase { get; set; }

    public string Describe() => Type == EndpointType.Sftp
        ? $"SFTP {Username}@{Host}:{Port}{Root}"
        : $"本地 {Root}";
}

public sealed class SyncConfig
{
    public static readonly string[] DefaultExcludes =
    {
        "**/.git/", "**/.svn/", "**/bin/", "**/obj/", "*.tmp", "~$*", "Thumbs.db", ".DS_Store"
    };

    public string Name { get; set; } = string.Empty;
    public EndpointConfig Left { get; set; } = new();
    public EndpointConfig Right { get; set; } = new();
    public SyncDirection Direction { get; set; } = SyncDirection.TwoWay;

    /// <summary>镜像模式下是否删除目标端多余的文件与目录。</summary>
    public bool MirrorDeleteExtraneous { get; set; } = true;

    public List<string> Excludes { get; set; } = new();

    public static SyncConfig CreateDefault(string name) => new()
    {
        Name = name,
        Excludes = new List<string>(DefaultExcludes)
    };
}

public sealed record FileEntry(string RelativePath, bool IsDirectory, long Length, DateTime LastWriteUtc);

public static class SyncText
{
    public static string Direction(SyncDirection direction) => direction switch
    {
        SyncDirection.MirrorLeftToRight => "左 → 右 镜像",
        SyncDirection.MirrorRightToLeft => "右 → 左 镜像",
        _ => "双向（按修改时间）"
    };
}

public static class AppJson
{
    public static JsonSerializerOptions Options { get; } = CreateOptions();

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true,
            DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        return options;
    }
}