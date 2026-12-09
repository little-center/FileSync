using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>
/// 文件对比：左右两块独立区域分别显示 ①、② 两端的文件内容，可直接编辑并各自保存。
/// 两端都能加载时按行对齐、差异行标红，并在中间给出「左覆盖右 / 右覆盖左」的箭头；
/// 某端无法读取或不是文本时，该区域只显示原因。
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

    /// <summary>两端全部行；保存与统计都基于它，不受「仅显示差异」影响。</summary>
    private readonly List<DiffRow> _allRows = new();

    /// <summary>当前显示在三个列表里的行。</summary>
    private readonly List<DiffRow> _rows = new();

    /// <summary>差异块，按出现顺序排列，「上一个 / 下一个」在此基础上跳转。</summary>
    private readonly List<DiffBlock> _blocks = new();

    private bool _showOnlyChanges;
    private int _currentBlockIndex = -1;

    private bool _leftLoaded;
    private bool _rightLoaded;
    private Encoding _leftEncoding = new UTF8Encoding(false);
    private Encoding _rightEncoding = new UTF8Encoding(false);
    private bool _leftBom;
    private bool _rightBom;
    private bool _leftEndsWithNewline;
    private bool _rightEndsWithNewline;

    /// <summary>是否已把编辑结果写回文件；关闭后调用方据此决定是否刷新同步计划。</summary>
    public bool ContentChanged { get; private set; }

    /// <summary>「用 ① 覆盖 ②」的箭头；从右往左排版时 ①② 两列左右互换，箭头方向也要反向。</summary>
    public string OverwriteRightGlyph => L10n.LayoutDirection == FlowDirection.RightToLeft ? "←" : "→";

    /// <summary>「用 ② 覆盖 ①」的箭头。</summary>
    public string OverwriteLeftGlyph => L10n.LayoutDirection == FlowDirection.RightToLeft ? "→" : "←";

    public DiffDialog(SyncConfig config, string relativePath, bool leftExists, bool rightExists,
        bool onlyChanges = false)
    {
        InitializeComponent();
        FlowDirection = L10n.LayoutDirection;

        _config = config;
        _relativePath = relativePath;
        _leftExists = leftExists;
        _rightExists = rightExists;
        _showOnlyChanges = onlyChanges;
        BtnToggleChanges.Content = L10n.Get(_showOnlyChanges ? "DiffShowAll" : "DiffOnlyChanges");

        TxtTitle.Text = relativePath;
        TxtLeftTitle.Text = "① " + L10n.DescribeEndpoint(config.Left);
        TxtRightTitle.Text = "② " + L10n.DescribeEndpoint(config.Right);
        TxtLeftStatus.Text = string.Empty;
        TxtRightStatus.Text = string.Empty;
        TxtSummary.Text = L10n.Get("DiffReading");

        Loaded += async (_, _) => await LoadAsync();
    }

    /// <summary>一组连续的差异行；中间箭头按块显示，一次覆盖整块。</summary>
    public sealed class DiffBlock
    {
        public List<DiffRow> Rows { get; } = new();
    }

    /// <summary>对比中的一行：左右行号、可编辑文本、差异标记，以及所属差异块。</summary>
    public sealed class DiffRow : INotifyPropertyChanged
    {
        private string _leftLine = string.Empty;
        private string _rightLine = string.Empty;
        private bool _leftChanged;
        private bool _rightChanged;
        private bool _showArrows;

        public string LeftNumber { get; init; } = string.Empty;

        public string RightNumber { get; init; } = string.Empty;

        /// <summary>「仅显示差异」时插在两个差异块之间的一行分隔线，不参与编辑与保存。</summary>
        public bool IsSeparator { get; init; }

        public DiffBlock? Block { get; init; }

        public string LeftLine
        {
            get => _leftLine;
            set => Set(ref _leftLine, value);
        }

        public string RightLine
        {
            get => _rightLine;
            set => Set(ref _rightLine, value);
        }

        public bool LeftChanged
        {
            get => _leftChanged;
            set => Set(ref _leftChanged, value);
        }

        public bool RightChanged
        {
            get => _rightChanged;
            set => Set(ref _rightChanged, value);
        }

        public bool ShowArrows
        {
            get => _showArrows;
            init => _showArrows = value;
        }

        public void HideArrows()
        {
            if (!_showArrows)
            {
                return;
            }

            _showArrows = false;
            OnPropertyChanged(nameof(ShowArrows));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private void Set(ref string field, string value, [CallerMemberName] string? name = null)
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged(name);
        }

        private void Set(ref bool field, bool value, [CallerMemberName] string? name = null)
        {
            if (field == value)
            {
                return;
            }

            field = value;
            OnPropertyChanged(name);
        }

        private void OnPropertyChanged(string? name) =>
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    private async Task LoadAsync()
    {
        var left = await ReadSideAsync(_config.Left, _leftExists);
        var right = await ReadSideAsync(_config.Right, _rightExists);

        _leftLoaded = left.Lines is not null;
        _rightLoaded = right.Lines is not null;
        if (left.Encoding is not null)
        {
            _leftEncoding = left.Encoding;
            _leftBom = left.HasBom;
            _leftEndsWithNewline = left.EndsWithNewline;
        }

        if (right.Encoding is not null)
        {
            _rightEncoding = right.Encoding;
            _rightBom = right.HasBom;
            _rightEndsWithNewline = right.EndsWithNewline;
        }

        TxtLeftStatus.Text = left.Error ?? string.Format(L10n.Get("DiffLineCount"), left.Lines!.Count);
        TxtRightStatus.Text = right.Error ?? string.Format(L10n.Get("DiffLineCount"), right.Lines!.Count);
        ApplySide(true, _leftLoaded, left.Error);
        ApplySide(false, _rightLoaded, right.Error);

        if (_leftLoaded && _rightLoaded)
        {
            BuildAlignedRows(left.Lines!, right.Lines!);
            UpdateSummary();
        }
        else if (_leftLoaded)
        {
            BuildSingleSideRows(left.Lines!, true);
            TxtSummary.Text = L10n.Get("DiffCannotCompare");
        }
        else if (_rightLoaded)
        {
            BuildSingleSideRows(right.Lines!, false);
            TxtSummary.Text = L10n.Get("DiffCannotCompare");
        }
        else
        {
            TxtSummary.Text = L10n.Get("DiffNeitherLoaded");
        }

        ApplyFilter();
    }

    /// <summary>
    /// 按「仅显示差异」开关重建三个列表的数据源；块首行仍然显示覆盖箭头，
    /// 仅显示差异时在相邻差异块之间补一行分隔线。
    /// </summary>
    private void ApplyFilter()
    {
        _rows.Clear();
        DiffBlock? previousBlock = null;
        var hasShown = false;
        foreach (var row in _allRows)
        {
            if (_showOnlyChanges && !row.LeftChanged && !row.RightChanged)
            {
                continue;
            }

            // 差异块之间空开一行，避免相邻块糊成一片
            if (_showOnlyChanges && hasShown && !ReferenceEquals(previousBlock, row.Block))
            {
                _rows.Add(new DiffRow { IsSeparator = true });
            }

            _rows.Add(row);
            previousBlock = row.Block;
            hasShown = true;
        }

        _currentBlockIndex = -1;
        LstLeft.ItemsSource = null;
        LstMid.ItemsSource = null;
        LstRight.ItemsSource = null;
        LstLeft.ItemsSource = _rows;
        LstMid.ItemsSource = _rows;
        LstRight.ItemsSource = _rows;
    }

    /// <summary>在「显示全部」与「仅显示差异」之间切换。</summary>
    private void BtnToggleChanges_Click(object sender, RoutedEventArgs e)
    {
        _showOnlyChanges = !_showOnlyChanges;
        BtnToggleChanges.Content = L10n.Get(_showOnlyChanges ? "DiffShowAll" : "DiffOnlyChanges");
        ApplyFilter();
    }

    private void BtnPrevDiff_Click(object sender, RoutedEventArgs e) => NavigateDiff(-1);

    private void BtnNextDiff_Click(object sender, RoutedEventArgs e) => NavigateDiff(1);

    /// <summary>跳到上一个 / 下一个差异块，把块首行滚到顶部；到头后回绕。</summary>
    private void NavigateDiff(int delta)
    {
        var blocks = ActiveBlocks();
        if (blocks.Count == 0)
        {
            return;
        }

        _currentBlockIndex = _currentBlockIndex < 0
            ? (delta > 0 ? 0 : blocks.Count - 1)
            : (_currentBlockIndex + delta + blocks.Count) % blocks.Count;

        var index = _rows.IndexOf(blocks[_currentBlockIndex].Rows[0]);
        if (index >= 0)
        {
            // 列表按行滚动，VerticalOffset 的单位就是行号。
            FindScrollViewer(LstLeft)?.ScrollToVerticalOffset(index);
        }
    }

    /// <summary>仍然存在差异的块；覆盖后整块变为一致的不再计入。</summary>
    private List<DiffBlock> ActiveBlocks() =>
        _blocks.Where(block => block.Rows.Any(row => row.LeftChanged || row.RightChanged)).ToList();

    /// <summary>滚动事件在三个列表与整体滚动条之间同步位置，避免互相触发的循环。</summary>
    private bool _syncingScroll;

    private void Pane_ScrollChanged(object sender, ScrollChangedEventArgs e)
    {
        if (sender is not ListBox source)
        {
            return;
        }

        // 行内 TextBox 的滚动也会冒泡到这里，只处理列表自身的垂直滚动。
        if (e.OriginalSource is not ScrollViewer selfViewer || !ReferenceEquals(selfViewer, FindScrollViewer(source)))
        {
            return;
        }

        if (!_syncingScroll)
        {
            UpdateOverallScrollbar(e);
        }

        if (_syncingScroll || e.VerticalChange == 0)
        {
            return;
        }

        _syncingScroll = true;
        try
        {
            foreach (var pane in new[] { LstLeft, LstMid, LstRight })
            {
                if (ReferenceEquals(pane, source))
                {
                    continue;
                }

                var viewer = FindScrollViewer(pane);
                if (viewer is not null && Math.Abs(viewer.VerticalOffset - e.VerticalOffset) > 0.001)
                {
                    viewer.ScrollToVerticalOffset(e.VerticalOffset);
                }
            }
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    /// <summary>让整体滚动条的范围、视口与位置跟随内容高度。</summary>
    private void UpdateOverallScrollbar(ScrollChangedEventArgs e)
    {
        var maximum = Math.Max(e.ExtentHeight, e.ViewportHeight);
        if (ScrollRows.Maximum != maximum)
        {
            ScrollRows.Maximum = maximum;
        }

        if (ScrollRows.ViewportSize != e.ViewportHeight)
        {
            ScrollRows.ViewportSize = e.ViewportHeight;
        }

        if (ScrollRows.LargeChange != e.ViewportHeight)
        {
            ScrollRows.LargeChange = e.ViewportHeight;
        }

        ScrollRows.SmallChange = 1;

        if (!_syncingScroll && Math.Abs(ScrollRows.Value - e.VerticalOffset) > 0.5)
        {
            ScrollRows.Value = e.VerticalOffset;
        }
    }

    private void ScrollRows_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_syncingScroll)
        {
            return;
        }

        _syncingScroll = true;
        try
        {
            foreach (var pane in new[] { LstLeft, LstMid, LstRight })
            {
                FindScrollViewer(pane)?.ScrollToVerticalOffset(e.NewValue);
            }
        }
        finally
        {
            _syncingScroll = false;
        }
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject element)
    {
        if (element is ScrollViewer viewer)
        {
            return viewer;
        }

        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(element); i++)
        {
            var found = FindScrollViewer(VisualTreeHelper.GetChild(element, i));
            if (found is not null)
            {
                return found;
            }
        }

        return null;
    }

    private void ApplySide(bool left, bool loaded, string? error)
    {
        var errorHost = left ? LeftErrorHost : RightErrorHost;
        var errorText = left ? TxtLeftError : TxtRightError;
        var saveButton = left ? BtnSaveLeft : BtnSaveRight;

        errorHost.Visibility = loaded ? Visibility.Collapsed : Visibility.Visible;
        errorText.Text = error ?? string.Empty;
        saveButton.Visibility = loaded ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>两端都能加载：按 Myers 对齐结果建行，连续差异行归为一个块。</summary>
    private void BuildAlignedRows(IReadOnlyList<string> left, IReadOnlyList<string> right)
    {
        var diff = TextDiff.Build(JoinLines(left), JoinLines(right));
        var leftNumber = 0;
        var rightNumber = 0;
        DiffBlock? current = null;

        foreach (var line in diff)
        {
            var changed = line.LeftChanged || line.RightChanged;
            DiffBlock? block = null;
            var blockStart = false;

            if (changed)
            {
                if (current is null)
                {
                    current = new DiffBlock();
                    blockStart = true;
                    _blocks.Add(current);
                }

                block = current;
            }
            else
            {
                current = null;
            }

            var row = new DiffRow
            {
                LeftNumber = line.Left is null ? string.Empty : (++leftNumber).ToString(),
                RightNumber = line.Right is null ? string.Empty : (++rightNumber).ToString(),
                LeftLine = line.Left ?? string.Empty,
                RightLine = line.Right ?? string.Empty,
                LeftChanged = line.LeftChanged,
                RightChanged = line.RightChanged,
                Block = block,
                ShowArrows = blockStart
            };

            block?.Rows.Add(row);
            _allRows.Add(row);
        }
    }

    /// <summary>只有一端能加载：按该端自身的行建行，并整片标红提示缺少对照。</summary>
    private void BuildSingleSideRows(IReadOnlyList<string> lines, bool left)
    {
        for (var i = 0; i < lines.Count; i++)
        {
            var number = (i + 1).ToString();
            _allRows.Add(new DiffRow
            {
                LeftNumber = left ? number : string.Empty,
                RightNumber = left ? string.Empty : number,
                LeftLine = left ? lines[i] : string.Empty,
                RightLine = left ? string.Empty : lines[i],
                LeftChanged = left,
                RightChanged = !left
            });
        }
    }

    private void UpdateSummary()
    {
        var blocks = ActiveBlocks();
        var changed = _allRows.Count(r => r.LeftChanged || r.RightChanged);
        TxtSummary.Text = blocks.Count == 0
            ? L10n.Get("DiffIdentical")
            : string.Format(L10n.Get("DiffSummary"), blocks.Count, changed);

        BtnPrevDiff.IsEnabled = blocks.Count > 0;
        BtnNextDiff.IsEnabled = blocks.Count > 0;
    }

    private static string JoinLines(IReadOnlyList<string> lines) => string.Join("\n", lines);

    /// <summary>读取一端的内容；失败时 Lines 为 null，Error 为可在区域中显示的原因。</summary>
    private async Task<SideContent> ReadSideAsync(EndpointConfig endpoint, bool exists)
    {
        if (!exists)
        {
            return new SideContent(null, L10n.Get("SideMissing"));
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
                    return new SideContent(null, L10n.Get("SideTooLarge"));
                }

                buffer.Write(chunk, 0, read);
            }

            var bytes = buffer.ToArray();
            if (!LooksLikeText(bytes))
            {
                return new SideContent(null, L10n.Get("SideNotText"));
            }

            var decoded = DecodeText(bytes);
            return decoded.Text is null
                ? new SideContent(null, L10n.Get("SideUnknownEncoding"))
                : new SideContent(TextDiff.SplitLines(decoded.Text), null, decoded.Encoding, decoded.HasBom,
                    decoded.Text.EndsWith('\n'));
        }
        catch (Exception ex)
        {
            return new SideContent(null, L10n.Get("SideReadFailed") + ex.Message);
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

    /// <summary>按 BOM、UTF-8、GB18030 的顺序识别编码并解码，返回文本与保存时应使用的编码。</summary>
    private static (string? Text, Encoding? Encoding, bool HasBom) DecodeText(byte[] bytes)
    {
        if (bytes.Length == 0)
        {
            return (string.Empty, new UTF8Encoding(false), false);
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF)
        {
            var text = TryDecode(bytes, 3, new UTF8Encoding(false, true));
            return (text, new UTF8Encoding(true), true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE)
        {
            return (Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2), Encoding.Unicode, true);
        }

        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF)
        {
            return (Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2), Encoding.BigEndianUnicode, true);
        }

        var utf8 = TryDecode(bytes, 0, new UTF8Encoding(false, true));
        if (utf8 is not null)
        {
            return (utf8, new UTF8Encoding(false), false);
        }

        var gb = GetGb18030();
        return gb is null ? (null, null, false) : (TryDecode(bytes, 0, gb), gb, false);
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

    private async void BtnSaveLeft_Click(object sender, RoutedEventArgs e) => await SaveSideAsync(true);

    private async void BtnSaveRight_Click(object sender, RoutedEventArgs e) => await SaveSideAsync(false);

    /// <summary>把该侧当前（可能已编辑）的内容写回文件，沿用读取时识别出的编码。</summary>
    private async Task SaveSideAsync(bool left)
    {
        var endpoint = left ? _config.Left : _config.Right;
        var encoding = left ? _leftEncoding : _rightEncoding;
        var bom = left ? _leftBom : _rightBom;
        var status = left ? TxtLeftStatus : TxtRightStatus;
        var button = left ? BtnSaveLeft : BtnSaveRight;

        var text = string.Join("\r\n", _allRows.Select(r => left ? r.LeftLine : r.RightLine));
        if (left ? _leftEndsWithNewline : _rightEndsWithNewline)
        {
            text += "\r\n";
        }

        button.IsEnabled = false;
        try
        {
            using var provider = ProviderFactory.Create(endpoint);
            using var buffer = new MemoryStream();
            if (bom)
            {
                var preamble = encoding.GetPreamble();
                buffer.Write(preamble, 0, preamble.Length);
            }

            var body = encoding.GetBytes(text);
            buffer.Write(body, 0, body.Length);
            buffer.Position = 0;

            await provider.WriteAsync(_relativePath, buffer, DateTime.UtcNow);
            ContentChanged = true;
            status.Text = string.Format(L10n.Get("SavedAt"), DateTime.Now.ToString("HH:mm:ss"));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L10n.Get("SaveFailed") + ex.Message, L10n.Get("SaveTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            button.IsEnabled = true;
        }
    }

    /// <summary>用左侧内容覆盖右侧（整个差异块）。</summary>
    private void OverwriteRight_Click(object sender, RoutedEventArgs e) => Overwrite(sender, true);

    /// <summary>用右侧内容覆盖左侧（整个差异块）。</summary>
    private void OverwriteLeft_Click(object sender, RoutedEventArgs e) => Overwrite(sender, false);

    private void Overwrite(object sender, bool leftToRight)
    {
        if ((sender as FrameworkElement)?.DataContext is not DiffRow row || row.Block is null)
        {
            return;
        }

        foreach (var target in row.Block.Rows)
        {
            if (leftToRight)
            {
                target.RightLine = target.LeftLine;
            }
            else
            {
                target.LeftLine = target.RightLine;
            }

            target.LeftChanged = false;
            target.RightChanged = false;
        }

        row.Block.Rows[0].HideArrows();
        UpdateSummary();

        // 仅显示差异时，被覆盖为一致的行应立刻从视图中消失。
        if (_showOnlyChanges)
        {
            ApplyFilter();
        }
    }

    private sealed record SideContent(IReadOnlyList<string>? Lines, string? Error, Encoding? Encoding = null,
        bool HasBom = false, bool EndsWithNewline = false);
}