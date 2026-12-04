using System.Windows;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>试运行计划预览：左右分列显示 ①、② 端待操作的文件，中间箭头指示方向。</summary>
public partial class SyncPreviewDialog : Window
{
    public SyncPreviewDialog(SyncConfig config, IReadOnlyList<SyncPreviewItem> items)
    {
        InitializeComponent();

        TxtHeader.Text = $"{config.Name}（{SyncText.Direction(config.Direction)}）";
        TxtLeftTitle.Text = "① " + config.Left.Describe();
        TxtRightTitle.Text = "② " + config.Right.Describe();

        var copies = items.Count(i => i.Kind is SyncActionKind.CopyLeftToRight or SyncActionKind.CopyRightToLeft);
        var deletes = items.Count(i => i.Kind is SyncActionKind.DeleteLeft or SyncActionKind.DeleteRight);
        TxtSummary.Text = $"共复制 {copies} 个文件，删除 {deletes} 个";

        Positions = items.Select(BuildRow).ToList();
        LstRows.ItemsSource = Positions;
    }

    public IReadOnlyList<SyncPreviewRow> Positions { get; }

    /// <summary>计划中的一行：左右两端的文件、中间箭头，以及删除线 / 灰色标记。</summary>
    public sealed class SyncPreviewRow
    {
        public string Left { get; init; } = string.Empty;

        public string Right { get; init; } = string.Empty;

        public string Arrow { get; init; } = string.Empty;

        public bool LeftDeleted { get; init; }

        public bool RightDeleted { get; init; }

        public bool LeftMuted { get; init; }

        public bool RightMuted { get; init; }
    }

    private static SyncPreviewRow BuildRow(SyncPreviewItem item) => item.Kind switch
    {
        SyncActionKind.CopyLeftToRight => new SyncPreviewRow
        {
            Left = item.RelativePath,
            Arrow = "→",
            Right = item.TargetExists ? item.RelativePath : string.Empty,
            RightMuted = item.TargetExists
        },
        SyncActionKind.CopyRightToLeft => new SyncPreviewRow
        {
            Right = item.RelativePath,
            Arrow = "←",
            Left = item.TargetExists ? item.RelativePath : string.Empty,
            LeftMuted = item.TargetExists
        },
        SyncActionKind.DeleteLeft => new SyncPreviewRow { Left = item.RelativePath, LeftDeleted = true },
        SyncActionKind.DeleteRight => new SyncPreviewRow { Right = item.RelativePath, RightDeleted = true },
        _ => new SyncPreviewRow { Left = item.RelativePath }
    };

    private void Confirm_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}