namespace FileSync.Core;

/// <summary>并排对比中的一行：左右两侧的文本，null 表示该侧没有对应行。</summary>
public sealed record DiffLine(string? Left, string? Right, bool LeftChanged, bool RightChanged);

/// <summary>
/// 按行用 Myers 差分算法求最短编辑脚本，生成左右对齐的差异行；连续的删除与新增会配对到同一行，
/// 便于在左右两侧同时高亮差异。
/// </summary>
public static class TextDiff
{
    /// <summary>编辑距离超过此值时退化为逐行对齐，避免回溯记录占用过多内存。</summary>
    private const int MaxEditDistance = 2000;

    public static IReadOnlyList<DiffLine> Build(string leftText, string rightText)
    {
        var left = SplitLines(leftText);
        var right = SplitLines(rightText);
        return MergeRuns(AlignByMyers(left, right));
    }

    private sealed record Raw(string? Left, string? Right, bool Equal);

    /// <summary>
    /// Myers O(ND) 差分：逐轮扩大编辑距离 d，记录每轮开始时的最远到达位置（v 数组），
    /// 命中终点后回溯出编辑脚本。
    /// </summary>
    private static List<Raw> AlignByMyers(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var n = left.Count;
        var m = right.Count;
        var max = n + m;
        var offset = max + 1;
        var v = new int[2 * max + 3];
        var trace = new List<int[]>();

        for (var d = 0; d <= max; d++)
        {
            // 只保留本轮可能用到的 k 区间 [-d-1, d+1]，避免整份 v 数组的重复拷贝
            var snapshot = new int[2 * d + 3];
            for (var k = -d - 1; k <= d + 1; k++)
            {
                snapshot[k + d + 1] = v[offset + k];
            }

            trace.Add(snapshot);

            for (var k = -d; k <= d; k += 2)
            {
                int x;
                if (k == -d || (k != d && v[offset + k - 1] < v[offset + k + 1]))
                {
                    x = v[offset + k + 1];
                }
                else
                {
                    x = v[offset + k - 1] + 1;
                }

                var y = x - k;
                while (x < n && y < m && left[x] == right[y])
                {
                    x++;
                    y++;
                }

                v[offset + k] = x;
                if (x >= n && y >= m)
                {
                    return Backtrack(trace, left, right);
                }
            }

            if (d >= MaxEditDistance)
            {
                return AlignByIndex(left, right);
            }
        }

        return AlignByIndex(left, right);
    }

    private static List<Raw> Backtrack(List<int[]> trace, IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var rows = new List<Raw>();
        int x = left.Count;
        int y = right.Count;

        for (var d = trace.Count - 1; d >= 0; d--)
        {
            var v = trace[d];
            var k = x - y;

            int prevK;
            if (k == -d || (k != d && v[k - 1 + d + 1] < v[k + 1 + d + 1]))
            {
                prevK = k + 1;
            }
            else
            {
                prevK = k - 1;
            }

            var prevX = v[prevK + d + 1];
            var prevY = prevX - prevK;

            while (x > prevX && y > prevY)
            {
                rows.Add(new Raw(left[x - 1], right[y - 1], true));
                x--;
                y--;
            }

            if (d > 0)
            {
                if (x == prevX + 1)
                {
                    rows.Add(new Raw(left[prevX], null, false));
                }
                else if (y == prevY + 1)
                {
                    rows.Add(new Raw(null, right[prevY], false));
                }
            }

            x = prevX;
            y = prevY;
        }

        rows.Reverse();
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