using System.Windows;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>同步过程中显示的单框三段式进度：操作说明、进度条、待操作/总数。</summary>
public partial class SyncProgressDialog : Window
{
    public SyncProgressDialog()
    {
        InitializeComponent();
    }

    public void UpdateProgress(SyncProgress progress)
    {
        TxtMessage.Text = progress.Message;

        if (progress.Total < 0)
        {
            Bar.IsIndeterminate = true;
            TxtCount.Text = "正在统计文件…";
            return;
        }

        Bar.IsIndeterminate = false;
        Bar.Maximum = Math.Max(progress.Total, 1);
        Bar.Value = Math.Min(progress.Completed, progress.Total);
        TxtCount.Text = $"剩余 {progress.Total - progress.Completed} / 共 {progress.Total}";
    }
}