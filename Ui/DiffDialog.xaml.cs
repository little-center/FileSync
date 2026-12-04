using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>
/// 文件对比：左右两块独立区域分别显示 ①、② 两端的文件内容，差异行用红色底纹突出。
/// 某端无法读取或不是文本时，该区域只显示原因，不加载内容。
/// </summary>
public partial class DiffDialog : Window
{
    /// <summary>单个文件读取上限，超过则不加载内容，避免把超大文件读进内存。</summary>
    private const int MaxBytes = 4 * 1024 * 1024;

    private static Encoding? _gb18030;
    private static bool _codePagesTried;

    private readonly SyncConfig _config;
    private readonly string _relativePath;
    private readonly bool _leftExists;
    private readonly bool _rightExists;
    private bool _syncing;

    public DiffDialog(SyncConfig config, string relativePath, bool leftExists, bool rightExists)
    {
        InitializeComponent();

        _config = config;
        _relativePath = relativePath;
        _leftExists = leftExists;
        _rightExists = rightExists;

        TxtTitle.Text = relativePath;
        TxtLeftTitle.Text = "① " + config.Left.Describe();
        TxtRightTitle.Text = "② " + config.Right.Describe();
        TxtLeftStatus.Text = string.Empty;
        TxtRightStatus.Text = string.Empty;
        TxtSummary.Text = "正在读取文件…";

        Loaded += async (_, _) => await LoadAsync();
    }

    /// <summary>区域中的一行：源文件行号、文本，以及该行是否与另一端不同（用红色底纹标出）。</summary>
    public sealed class LineItem
    {
        public string Number { get; init; } = string.Empty;

        public string Text { get; init; } = string.Empty;

        public bool Changed { get; init; }
    }

    private async Task LoadAsync()
    {
        var left = await ReadSideAsync(_config.Left, _leftExists);
        var right = await ReadSideAsync(_config.Right, _rightExists);

        TxtLeftStatus.Text = left.Error ?? $"{left.Lines!.Count} 行";
        TxtRightStatus.Text = right.Error ?? $"{right.Lines!.Count} 行";

        if (left.Lines is null || right.Lines is null)
        {
            // 任一端无法加载时不做逐行比对；另一侧已加载的内容整屏标红，提示缺少对照
            BindLines(LstLeft, ToItems(left.Lines, right.Lines is null));
            BindLines(LstRight, ToItems(right.Lines, left.Lines is null));
            TxtSummary.Text = "无法比较两端内容，原因见各区域标题";
            return;
        }

        var diff = TextDiff.Build(JoinLines(left.Lines), JoinLines(right.Lines));
        var leftRows = new List<LineItem>(diff.Count);
        var rightRows = new List<LineItem>(diff.Count);
        var leftNo = 0;
        var rightNo = 0;

        foreach (var line in diff)
        {
            // 行号按各自源文件累加，缺失的一侧留空
            var leftNumber = line.Left is null ? string.Empty : (++leftNo).ToString();
            var rightNumber = line.Right is null ? string.Empty : (++rightNo).ToString();
            leftRows.Add(new LineItem { Number = leftNumber, Text = line.Left ?? string.Empty, Changed = line.LeftChanged });
            rightRows.Add(new LineItem { Number = rightNumber, Text = line.Right ?? string.Empty, Changed = line.RightChanged });
        }

        BindLines(LstLeft, leftRows);
        BindLines(LstRight, rightRows);

        var changes = diff.Count(l => l.LeftChanged || l.RightChanged);
        TxtSummary.Text = changes == 0 ? "两端内容一致" : $"共 {changes} 行存在差异";
    }

    private static void BindLines(ItemsControl target, IEnumerable<LineItem>? lines) =>
        target.ItemsSource = lines?.ToList() ?? new List<LineItem>();

    /// <summary>某端无法加载时，把已读到的文本行转成显示行；另一端缺失时整侧标红。</summary>
    private static IEnumerable<LineItem>? ToItems(IReadOnlyList<string>? lines, bool highlight) =>
        lines?.Select((text, index) => new LineItem
        {
            Number = (index + 1).ToString(),
            Text = text,
            Changed = highlight
        });

    private static string JoinLines(IReadOnlyList<string> lines) => string.Join("\n", lines);

    /// <summary>读取一端的内容；失败时 Lines 为 null，Error 为可在区域中显示的原因。</summary>
    private async Task<SideContent> ReadSideAsync(EndpointConfig endpoint, bool exists)
    {
        if (!exists)
        {
            return new SideContent(null, "该端没有此文件");
        }

        try
        {
            using var provider = ProviderFactory.Create(endpoint);
            await using var stream = await provider.OpenReadAsync(_relativePath);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0)
            {
                if (buffer.Length + read > MaxBytes)
                {
                    return new SideContent(null, "文件超过 4 MB，无法加载");
                }

                buffer.Write(chunk, 0, read);
            }

            var bytes = buffer.ToArray();
            if (!LooksLikeText(bytes))
            {
                return new SideContent(null, "非文本文件，无法加载");
            }

            var text = DecodeText(bytes);
            return text is null
                ? new SideContent(null, "无法识别文本编码，无法加载")
                : new SideContent(TextDiff.SplitLines(text), null);
        }
        catch (Exception ex)
        {
            return new SideContent(null, "读取失败：" + ex.Message);
        }
    }

    /// <summary>
    /// 依据内容判断是否为文本：含 NUL 字节或控制字符比例过高视为二进制，
    /// 不看扩展名，因此改名的文本文件仍可正常对比。
    /// </summary>
    private static bool LooksLikeText(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return true;
        }

        // UTF-16 文本本身会含 NUL 字节，先按 BOM 认定
        if (bytes.Length >= 2 &&
            ((bytes[0] == 0xFF && bytes[1] == 0xFE) || (bytes[0] == 0xFE && bytes[1] == 0xFF)))
        {
            return true;
        }

        var control = 0;
        foreach (var b in bytes)
        {
            if (b == 0)
            {
                return false;
            }

            if (b < 0x20 && b is not (byte)'\t' and not (byte)'\r' and not (byte)'\n' and not (byte)'\f')
            {
                control++;
            }
        }

        return control <= bytes.Length / 50;
    }

    /// <summary>按 BOM、UTF-8、GB18030 的顺序解码；都失败时返回 null。</summary>
    private static string? DecodeText(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            return TryDecode(bytes, 3, new UTF8Encoding(false, true));
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }

        var utf8 = TryDecode(bytes, 0, new UTF8Encoding(false, true));
        if (utf8 is not null)
        {
            return utf8;
        }

        var gb = GetGb18030();
        return gb is null ? null : TryDecode(bytes, 0, gb);
    }

    private static string? TryDecode(byte[] bytes, int offset, Encoding encoding)
    {
        try
        {
            return encoding.GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
    }

    /// <summary>取 GB18030 编码器（需要注册代码页提供程序），不可用时返回 null。</summary>
    private static Encoding? GetGb18030()
    {
        if (_codePagesTried)
        {
            return _gb18030;
        }

        _codePagesTried = true;
        try
        {
            Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
            _gb18030 = Encoding.GetEncoding("GB18030", EncoderFallback.ReplacementFallback,
                DecoderFallback.ExceptionFallback);
        }
        catch (Exception)
        {
            _gb18030 = null;
        }

        return _gb18030;
    }

    /// <summary>两块区域按行对齐，垂直滚动保持同步，便于对照差异。</summary>
    private void ScrollLeft_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
        SyncVertical(ScrollRight, e);

    private void ScrollRight_ScrollChanged(object sender, ScrollChangedEventArgs e) =>
        SyncVertical(ScrollLeft, e);

    private void SyncVertical(ScrollViewer target, ScrollChangedEventArgs e)
    {
        if (_syncing || e.VerticalChange == 0)
        {
            return;
        }

        _syncing = true;
        try
        {
            target.ScrollToVerticalOffset(e.VerticalOffset);
        }
        finally
        {
            _syncing = false;
        }
    }

    private sealed record SideContent(IReadOnlyList<string>? Lines, string? Error);
}