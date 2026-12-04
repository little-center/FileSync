using System.IO;
using System.Text;
using System.Windows;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>文件对比：左右分列显示 ①、② 两端同一文件的内容，差异行用红色底纹突出。</summary>
public partial class DiffDialog : Window
{
    /// <summary>单个文件读取上限，超过则不做对比，避免把超大文件读进内存。</summary>
    private const int MaxBytes = 4 * 1024 * 1024;

    private readonly SyncConfig _config;
    private readonly string _relativePath;
    private readonly bool _leftExists;
    private readonly bool _rightExists;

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
        TxtSummary.Text = "正在读取文件…";

        Loaded += async (_, _) => await LoadAsync();
    }

    public IReadOnlyList<DiffRow> Rows { get; private set; } = Array.Empty<DiffRow>();

    /// <summary>对比中的一行：左右两侧的文本与是否与对方不同。</summary>
    public sealed class DiffRow
    {
        public string Left { get; init; } = string.Empty;

        public string Right { get; init; } = string.Empty;

        public bool LeftChanged { get; init; }

        public bool RightChanged { get; init; }
    }

    private async Task LoadAsync()
    {
        try
        {
            var left = await ReadSideAsync(_config.Left, _leftExists);
            var right = await ReadSideAsync(_config.Right, _rightExists);

            if (left.TooLarge || right.TooLarge)
            {
                TxtSummary.Text = "文件超过 4 MB，暂不支持对比";
                return;
            }

            if (left.IsBinary || right.IsBinary)
            {
                TxtSummary.Text = "二进制文件，暂不支持对比";
                return;
            }

            var lines = TextDiff.Build(left.Text ?? string.Empty, right.Text ?? string.Empty);
            Rows = lines
                .Select(l => new DiffRow
                {
                    Left = l.Left ?? string.Empty,
                    Right = l.Right ?? string.Empty,
                    LeftChanged = l.LeftChanged,
                    RightChanged = l.RightChanged
                })
                .ToList();
            LstDiff.ItemsSource = Rows;

            var changes = lines.Count(l => l.LeftChanged || l.RightChanged);
            var summary = changes == 0 ? "两端内容一致" : $"共 {changes} 行存在差异";
            if (!_leftExists)
            {
                summary += "；① 端无此文件";
            }

            if (!_rightExists)
            {
                summary += "；② 端无此文件";
            }

            TxtSummary.Text = summary;
        }
        catch (Exception ex)
        {
            TxtSummary.Text = "读取失败：" + ex.Message;
        }
    }

    private async Task<SideContent> ReadSideAsync(EndpointConfig endpoint, bool exists)
    {
        if (!exists)
        {
            return new SideContent(null, false, false);
        }

        using var provider = ProviderFactory.Create(endpoint);
        await using var stream = await provider.OpenReadAsync(_relativePath);
        using var buffer = new MemoryStream();
        var chunk = new byte[81920];
        int read;
        while ((read = await stream.ReadAsync(chunk)) > 0)
        {
            if (buffer.Length + read > MaxBytes)
            {
                return new SideContent(null, true, false);
            }

            buffer.Write(chunk, 0, read);
        }

        var bytes = buffer.ToArray();
        for (var i = 0; i < Math.Min(bytes.Length, 8000); i++)
        {
            if (bytes[i] == 0)
            {
                return new SideContent(null, false, true);
            }
        }

        try
        {
            using var reader = new StreamReader(new MemoryStream(bytes), Encoding.UTF8, true);
            return new SideContent(await reader.ReadToEndAsync(), false, false);
        }
        catch (DecoderFallbackException)
        {
            return new SideContent(null, false, true);
        }
    }

    private sealed record SideContent(string? Text, bool TooLarge, bool IsBinary);
}