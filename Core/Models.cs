using System.Security.Cryptography;
using System.Text;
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

    /// <summary>SFTP 登录密码，落盘时经 DPAPI 加密，内存中保持明文。</summary>
    [JsonConverter(typeof(EncryptedStringConverter))]
    public string? Password { get; set; }

    public string? PrivateKeyPath { get; set; }

    /// <summary>私钥密码，落盘时经 DPAPI 加密，内存中保持明文。</summary>
    [JsonConverter(typeof(EncryptedStringConverter))]
    public string? PrivateKeyPassphrase { get; set; }

    /// <summary>本端（① 或 ②）的过滤规则；同步时两端的规则合并生效。</summary>
    public List<string> Excludes { get; set; } = new();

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

    /// <summary>旧版全局过滤规则，仅用于读取旧配置，读取后由 <see cref="Normalize"/> 迁移到两端。</summary>
    [JsonPropertyName("excludes")]
    public List<string>? LegacyExcludes { get; set; }

    public static SyncConfig CreateDefault(string name) => new()
    {
        Name = name,
        Left = new EndpointConfig { Excludes = new List<string>(DefaultExcludes) },
        Right = new EndpointConfig { Excludes = new List<string>(DefaultExcludes) }
    };

    /// <summary>把旧版全局过滤规则迁移为两端各自的规则，并清除旧字段，确保不再写回 JSON。</summary>
    public void Normalize()
    {
        Left ??= new EndpointConfig();
        Right ??= new EndpointConfig();

        if (LegacyExcludes is { Count: > 0 } legacy)
        {
            if (Left.Excludes.Count == 0)
            {
                Left.Excludes.AddRange(legacy);
            }

            if (Right.Excludes.Count == 0)
            {
                Right.Excludes.AddRange(legacy);
            }
        }

        LegacyExcludes = null;
    }
}

public sealed record FileEntry(string RelativePath, bool IsDirectory, long Length, DateTime LastWriteUtc);

public static class SyncText
{
    public static string Direction(SyncDirection direction) => direction switch
    {
        SyncDirection.MirrorLeftToRight => "① → ② 镜像",
        SyncDirection.MirrorRightToLeft => "② → ① 镜像",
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

/// <summary>
/// 敏感字符串的 JSON 转换器：写入时用 DPAPI（当前用户范围）加密并加 dpapi: 前缀，
/// 读取时自动解密；旧版明文配置仍可读取，并在下次保存时自动转为密文。
/// </summary>
public sealed class EncryptedStringConverter : JsonConverter<string?>
{
    private const string Prefix = "dpapi:";

    private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("FileSync.Endpoint");

    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        var value = reader.GetString();
        if (string.IsNullOrEmpty(value))
        {
            return null;
        }

        if (!value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return value;
        }

        try
        {
            var data = Convert.FromBase64String(value[Prefix.Length..]);
            var plain = ProtectedData.Unprotect(data, Entropy, DataProtectionScope.CurrentUser);
            return Encoding.UTF8.GetString(plain);
        }
        catch (Exception)
        {
            // 换用户或换机器后无法解密，按未设置密码处理
            return null;
        }
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (string.IsNullOrEmpty(value))
        {
            writer.WriteNullValue();
            return;
        }

        var data = ProtectedData.Protect(Encoding.UTF8.GetBytes(value), Entropy, DataProtectionScope.CurrentUser);
        writer.WriteStringValue(Prefix + Convert.ToBase64String(data));
    }
}