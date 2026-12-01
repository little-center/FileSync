using System.Text;
using System.Text.RegularExpressions;

namespace FileSync.Core;

/// <summary>
/// 过滤规则：
/// 1. 支持通配符 * ? 以及 **（任意层级）；
/// 2. 以 / 结尾表示目录（匹配该目录及其内部所有内容）；
/// 3. 不含 / 的规则只匹配文件/目录名；
/// 4. 以 regex: 开头的规则按正则表达式匹配完整相对路径。
/// </summary>
public sealed class PathFilter
{
    private readonly List<Rule> _rules = new();

    public PathFilter(IEnumerable<string>? patterns)
    {
        foreach (var pattern in patterns ?? Enumerable.Empty<string>())
        {
            Add(pattern);
        }
    }

    public int Count => _rules.Count;

    public void Add(string pattern)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            return;
        }

        var text = pattern.Trim().Replace('\\', '/');
        while (text.StartsWith("./", StringComparison.Ordinal))
        {
            text = text[2..];
        }

        if (text.Length == 0)
        {
            return;
        }

        if (text.StartsWith("regex:", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                _rules.Add(new Rule(new Regex(text[6..], RegexOptions.IgnoreCase | RegexOptions.Compiled), false));
            }
            catch (ArgumentException)
            {
                // 无效正则忽略，避免因一条规则导致整个同步失败
            }

            return;
        }

        var directoryOnly = text.EndsWith('/');
        if (directoryOnly)
        {
            text = text.TrimEnd('/');
        }

        if (text.Length == 0)
        {
            return;
        }

        var nameOnly = !text.Contains('/');
        var body = GlobToRegex(text) + (directoryOnly ? "(/.*)?" : "");
        try
        {
            _rules.Add(new Rule(new Regex("^" + body + "$", RegexOptions.IgnoreCase | RegexOptions.Compiled), nameOnly));
        }
        catch (ArgumentException)
        {
        }
    }

    public bool IsIgnored(string relativePath, bool isDirectory = false)
    {
        var path = relativePath.Replace('\\', '/');
        var index = path.LastIndexOf('/');
        var name = index >= 0 ? path[(index + 1)..] : path;

        foreach (var rule in _rules)
        {
            if (rule.NameOnly ? rule.Regex.IsMatch(name) : rule.Regex.IsMatch(path))
            {
                return true;
            }
        }

        return false;
    }

    private static string GlobToRegex(string glob)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < glob.Length; i++)
        {
            var c = glob[i];
            switch (c)
            {
                case '*':
                    if (i + 1 < glob.Length && glob[i + 1] == '*')
                    {
                        if (i + 2 < glob.Length && glob[i + 2] == '/')
                        {
                            builder.Append("(.*/)?");
                            i += 2;
                        }
                        else
                        {
                            builder.Append(".*");
                            i += 1;
                        }
                    }
                    else
                    {
                        builder.Append("[^/]*");
                    }

                    break;
                case '?':
                    builder.Append("[^/]");
                    break;
                default:
                    builder.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }

        return builder.ToString();
    }

    private sealed record Rule(Regex Regex, bool NameOnly);
}