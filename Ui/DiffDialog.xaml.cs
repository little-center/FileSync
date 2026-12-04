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

    /// <summary>区域中的一行文本；Changed 为 true 时该行用红色底纹标出。</summary>
    public sealed class LineItem
    {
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
            // 任一端无法加载时不做逐行比对，两端各自显示自己的内容
            BindLines(LstLeft, ToItems(left.Lines));
            BindLines(LstRight, ToItems(right.Lines));
            TxtSummary.Text = "无法比较两端内容，原因见各区域标题";
            return;
        }

        var diff = TextDiff.Build(JoinLines(left.Lines), JoinLines(right.Lines));
        BindLines(LstLeft, diff.Select(l => new LineItem
        {
            Text = l.Left ?? string.Empty,
            Changed = l.LeftChanged
        }));
        BindLines(LstRight, diff.Select(l => new LineItem
        {
            Text = l.Right ?? string.Empty,
            Changed = l.RightChanged
        }));

        var changes = diff.Count(l => l.LeftChanged || l.RightChanged);
        TxtSummary.Text = changes == 0 ? "两端内容一致" : $"共 {changes} 行存在差异";
    }

    private static void BindLines(ItemsControl target, IEnumerable<LineItem>? lines) =>
        target.ItemsSource = lines?.ToList() ?? new List<LineItem>();

    /// <summary>某端无法加载时，把已读到的文本行转成不带差异标记的显示行。</summary>
    private static IEnumerable<LineItem>? ToItems(IReadOnlyList<string>? lines) =>
        lines?.Select(text => new LineItem { Text = text });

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

            var text = DecodeText(buffer.ToArray());
            return text is null
                ? new SideContent(null, "非文本文件，无法加载")
                : new SideContent(TextDiff.SplitLines(text), null);
        }
        catch (Exception ex)
        {
            return new SideContent(null, "读取失败：" + ex.Message);
        }
    }

    /// <summary>把字节流解码为文本；含 NUL 字节、控制字符过多或不是 UTF-8 时返回 null。</summary>
    private static string? DecodeText(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return string.Empty;
        }

        var control = 0;
        foreach (var b in bytes)
        {
            if (b == 0)
            {
                return null;
            }

            if (b < 0x20 && b is not (byte)'\t' and not (byte)'\r' and not (byte)'\n')
            {
                control++;
            }
        }

        if (control > bytes.Length / 20)
        {
            return null;
        }

        var offset = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        try
        {
            var strict = new UTF8Encoding(false, true);
            return strict.GetString(bytes, offset, bytes.Length - offset);
        }
        catch (DecoderFallbackException)
        {
            return null;
        }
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