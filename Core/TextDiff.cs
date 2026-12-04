namespace FileSync.Core;

/// <summary>并排对比中的一行：左右两侧的文本，null 表示该侧没有对应行。</summary>
public sealed record DiffLine(string? Left, string? Right, bool LeftChanged, bool RightChanged);

/// <summary>
/// 按行做最长公共子序列比对，生成左右对齐的差异行；连续的删除与新增会配对到同一行，
/// 便于在左右两侧同时高亮差异。
/// </summary>
public static class TextDiff
{
    /// <summary>超过此格子数时退化为逐行对齐，避免大文件占用过多内存。</summary>
    private const long MaxCells = 4_000_000;

    public static IReadOnlyList<DiffLine> Build(string leftText, string rightText)
    {
        var left = SplitLines(leftText);
        var right = SplitLines(rightText);
        var raw = (long)(left.Count + 1) * (right.Count + 1) <= MaxCells
            ? AlignByLcs(left, right)
            : AlignByIndex(left, right);
        return MergeRuns(raw);
    }

    private sealed record Raw(string? Left, string? Right, bool Equal);

    private static List<Raw> AlignByLcs(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var n = left.Count;
        var m = right.Count;
        var dp = new int[n + 1, m + 1];

        for (var i = n - 1; i >= 0; i--)
        {
            for (var j = m - 1; j >= 0; j--)
            {
                dp[i, j] = left[i] == right[j]
                    ? dp[i + 1, j + 1] + 1
                    : Math.Max(dp[i + 1, j], dp[i, j + 1]);
            }
        }

        var rows = new List<Raw>();
        int a = 0, b = 0;
        while (a < n && b < m)
        {
            if (left[a] == right[b])
            {
                rows.Add(new Raw(left[a], right[b], true));
                a++;
                b++;
            }
            else if (dp[a + 1, b] >= dp[a, b + 1])
            {
                rows.Add(new Raw(left[a], null, false));
                a++;
            }
            else
            {
                rows.Add(new Raw(null, right[b], false));
                b++;
            }
        }

        while (a < n)
        {
            rows.Add(new Raw(left[a++], null, false));
        }

        while (b < m)
        {
            rows.Add(new Raw(null, right[b++], false));
        }

        return rows;
    }

    private static List<Raw> AlignByIndex(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var count = Math.Max(left.Count, right.Count);
        var rows = new List<Raw>(count);
        for (var i = 0; i < count; i++)
        {
            var l = i < left.Count ? left[i] : null;
            var r = i < right.Count ? right[i] : null;
            rows.Add(new Raw(l, r, l is not null && l == r));
        }

        return rows;
    }

    private static List<DiffLine> MergeRuns(List<Raw> raw)
    {
        var result = new List<DiffLine>(raw.Count);
        var index = 0;
        while (index < raw.Count)
        {
            if (raw[index].Equal)
            {
                result.Add(new DiffLine(raw[index].Left, raw[index].Right, false, false));
                index++;
                continue;
            }

            var lefts = new List<string?>();
            var rights = new List<string?>();
            while (index < raw.Count && !raw[index].Equal)
            {
                if (raw[index].Left is { } removed)
                {
                    lefts.Add(removed);
                }

                if (raw[index].Right is { } added)
                {
                    rights.Add(added);
                }

                index++;
            }

            var count = Math.Max(lefts.Count, rights.Count);
            for (var k = 0; k < count; k++)
            {
                result.Add(new DiffLine(
                    k < lefts.Count ? lefts[k] : null,
                    k < rights.Count ? rights[k] : null,
                    true,
                    true));
            }
        }

        return result;
    }

    /// <summary>按行拆分文本：统一换行符，并去掉结尾的换行产生的空行。</summary>
    public static IReadOnlyList<string> SplitLines(string text)
    {
        if (text.Length == 0)
        {
            return new List<string>();
        }

        var lines = text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n').ToList();
        if (lines.Count > 1 && lines[^1].Length == 0)
        {
            lines.RemoveAt(lines.Count - 1);
        }

        return lines;
    }
}