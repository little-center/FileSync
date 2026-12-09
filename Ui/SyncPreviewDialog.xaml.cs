using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>试运行计划预览：左右分列显示 ①、② 端待操作的文件，中间箭头指示方向。</summary>
public partial class SyncPreviewDialog : Window
{
    private readonly SyncConfig _config;

    public SyncPreviewDialog(SyncConfig config, IReadOnlyList<SyncPreviewItem> items)
    {
        InitializeComponent();
        FlowDirection = L10n.LayoutDirection;

        _config = config;
        TxtHeader.Text = config.Name;
        TxtLeftTitle.Text = "① " + L10n.DescribeEndpoint(config.Left);
        TxtRightTitle.Text = "② " + L10n.DescribeEndpoint(config.Right);

        ApplyItems(items);

        // 只有双向同步才提供右键菜单（对比 / 打开两端路径）
        if (config.Direction != SyncDirection.TwoWay)
        {
            LstRows.ContextMenu = null;
        }
    }

    public IReadOnlyList<SyncPreviewRow> Positions { get; private set; } = Array.Empty<SyncPreviewRow>();

    /// <summary>用新的计划填充列表与概要。</summary>
    private void ApplyItems(IReadOnlyList<SyncPreviewItem> items)
    {
        var copies = items.Count(i => i.Kind is SyncActionKind.CopyLeftToRight or SyncActionKind.CopyRightToLeft);
        var deletes = items.Count(i => i.Kind is SyncActionKind.DeleteLeft or SyncActionKind.DeleteRight);
        var conflicts = items.Count(i => i.Kind is SyncActionKind.Conflict);
        TxtSummary.Text = items.Count == 0
            ? L10n.Get("PreviewEmpty")
            : conflicts > 0
                ? string.Format(L10n.Get("PreviewSummaryConflicts"), copies, deletes, conflicts)
                : string.Format(L10n.Get("PreviewSummaryCopies"), copies, deletes);

        Positions = items.Select(i => BuildRow(i, _config)).ToList();
        LstRows.ItemsSource = Positions;
    }

    /// <summary>重新扫描两端并刷新计划；对比窗口保存过内容后调用。计划清空时自动关闭窗口。</summary>
    private async Task RefreshAsync()
    {
        try
        {
            var items = await Task.Run(() => SyncEngine.PreviewAsync(_config));
            ApplyItems(items);
            if (items.Count == 0)
            {
                Close();
            }
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, L10n.Get("PreviewRefreshFailed") + ex.Message, L10n.Get("PreviewTitle"),
                MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    /// <summary>计划中的一行：左右两端的文件、中间箭头，以及删除线 / 灰色标记、本地完整路径与两端是否存在。</summary>
    public sealed class SyncPreviewRow
    {
        public string Left { get; init; } = string.Empty;

        public string Right { get; init; } = string.Empty;

        public string Arrow { get; init; } = string.Empty;

        /// <summary>该文件相对同步根的路径，用于对比时读取两端内容。</summary>
        public string RelativePath { get; init; } = string.Empty;

        /// <summary>① 端是否存在该文件（含 SFTP 端）。</summary>
        public bool LeftExists { get; init; }

        /// <summary>② 端是否存在该文件（含 SFTP 端）。</summary>
        public bool RightExists { get; init; }

        /// <summary>① 端该文件的完整本地路径；该端没有此文件或不是本地路径时为空。</summary>
        public string LeftFullPath { get; init; } = string.Empty;

        /// <summary>② 端该文件的完整本地路径；该端没有此文件或不是本地路径时为空。</summary>
        public string RightFullPath { get; init; } = string.Empty;

        public bool LeftDeleted { get; init; }

        public bool RightDeleted { get; init; }

        public bool LeftMuted { get; init; }

        public bool RightMuted { get; init; }

        /// <summary>两端内容不同且修改时间相近，无法自动判断方向。</summary>
        public bool IsConflict { get; init; }
    }

    /// <summary>①、② 两列在从右往左排版时会左右互换，箭头方向也要跟着反向。</summary>
    private static string ArrowToRight => L10n.LayoutDirection == FlowDirection.RightToLeft ? "←" : "→";

    private static string ArrowToLeft => L10n.LayoutDirection == FlowDirection.RightToLeft ? "→" : "←";

    private static SyncPreviewRow BuildRow(SyncPreviewItem item, SyncConfig config) => item.Kind switch
    {
        SyncActionKind.CopyLeftToRight => new SyncPreviewRow
        {
            Left = item.RelativePath,
            LeftFullPath = FullPath(config.Left, item.RelativePath),
            LeftExists = true,
            Arrow = ArrowToRight,
            RelativePath = item.RelativePath,
            Right = item.TargetExists ? item.RelativePath : string.Empty,
            RightFullPath = item.TargetExists ? FullPath(config.Right, item.RelativePath) : string.Empty,
            RightExists = item.TargetExists,
            RightMuted = item.TargetExists
        },
        SyncActionKind.CopyRightToLeft => new SyncPreviewRow
        {
            Right = item.RelativePath,
            RightFullPath = FullPath(config.Right, item.RelativePath),
            RightExists = true,
            Arrow = ArrowToLeft,
            RelativePath = item.RelativePath,
            Left = item.TargetExists ? item.RelativePath : string.Empty,
            LeftFullPath = item.TargetExists ? FullPath(config.Left, item.RelativePath) : string.Empty,
            LeftExists = item.TargetExists,
            LeftMuted = item.TargetExists
        },
        SyncActionKind.DeleteLeft => new SyncPreviewRow
        {
            Left = item.RelativePath,
            LeftFullPath = FullPath(config.Left, item.RelativePath),
            LeftExists = true,
            RelativePath = item.RelativePath,
            LeftDeleted = true
        },
        SyncActionKind.DeleteRight => new SyncPreviewRow
        {
            Right = item.RelativePath,
            RightFullPath = FullPath(config.Right, item.RelativePath),
            RightExists = true,
            RelativePath = item.RelativePath,
            RightDeleted = true
        },
        SyncActionKind.Conflict => new SyncPreviewRow
        {
            Left = item.RelativePath,
            LeftFullPath = FullPath(config.Left, item.RelativePath),
            LeftExists = true,
            Arrow = L10n.Get("ArrowConflict"),
            Right = item.RelativePath,
            RightFullPath = FullPath(config.Right, item.RelativePath),
            RightExists = true,
            RelativePath = item.RelativePath,
            IsConflict = true
        },
        _ => new SyncPreviewRow { Left = item.RelativePath }
    };

    /// <summary>拼出本地文件路径；SFTP 端不做本地打开，返回空串。</summary>
    private static string FullPath(EndpointConfig endpoint, string relativePath) =>
        endpoint.Type == EndpointType.Local
            ? Path.Combine(endpoint.Root, relativePath.Replace('/', Path.DirectorySeparatorChar))
            : string.Empty;

    private void Confirm_Click(object sender, RoutedEventArgs e)
    {
        var conflicts = Positions.Count(p => p.IsConflict);
        if (conflicts > 0)
        {
            MessageBox.Show(this,
                string.Format(L10n.Get("ConflictMessage"), conflicts, Environment.NewLine),
                L10n.Get("ConflictTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        DialogResult = true;
    }

    /// <summary>右键时先选中光标所在行，避免菜单作用在上一次选中的行上。</summary>
    private void LstRows_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        var container = ItemsControl.ContainerFromElement(LstRows, e.OriginalSource as DependencyObject) as ListBoxItem;
        LstRows.SelectedItem = container?.DataContext;
    }

    private void RowMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (LstRows.SelectedItem is not SyncPreviewRow row)
        {
            ((ContextMenu)sender).IsOpen = false;
            return;
        }

        var showLeft = row.LeftFullPath.Length > 0;
        var showRight = row.RightFullPath.Length > 0;
        MenuOpenLeft.Visibility = showLeft ? Visibility.Visible : Visibility.Collapsed;
        MenuOpenRight.Visibility = showRight ? Visibility.Visible : Visibility.Collapsed;
        SepOpen.Visibility = showLeft || showRight ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void MenuCompare_Click(object sender, RoutedEventArgs e)
    {
        if (LstRows.SelectedItem is not SyncPreviewRow row)
        {
            return;
        }

        await CompareRowAsync(row);
    }

    private async void MenuCompareChanges_Click(object sender, RoutedEventArgs e)
    {
        if (LstRows.SelectedItem is not SyncPreviewRow row)
        {
            return;
        }

        await CompareRowAsync(row, true);
    }

    private void MenuOpenLeft_Click(object sender, RoutedEventArgs e) => OpenFile(SelectedRow?.LeftFullPath);

    private void MenuOpenRight_Click(object sender, RoutedEventArgs e) => OpenFile(SelectedRow?.RightFullPath);

    private SyncPreviewRow? SelectedRow => LstRows.SelectedItem as SyncPreviewRow;

    private void OpenFile(string? fullPath)
    {
        if (string.IsNullOrEmpty(fullPath) || !File.Exists(fullPath))
        {
            MessageBox.Show(this, L10n.Get("PathNotFound"), L10n.Get("OpenPathTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"/select,\"{fullPath}\"") { UseShellExecute = true });
    }

    /// <summary>在独立窗口中对比该行 ①、② 两端的文件内容；保存过内容则刷新计划。</summary>
    private async Task CompareRowAsync(SyncPreviewRow row, bool onlyChanges = false)
    {
        var dialog = new DiffDialog(_config, row.RelativePath, row.LeftExists, row.RightExists, onlyChanges)
        {
            Owner = this
        };
        dialog.ShowDialog();

        // 对比窗口里保存过文件时，两端内容已变化，重新扫描一次
        if (dialog.ContentChanged)
        {
            await RefreshAsync();
        }
    }
}