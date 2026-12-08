using System.Windows;
using FileSync.Core;

namespace FileSync.Ui;

/// <summary>同步过程中显示的单框三段式进度：操作说明、进度条、待操作/总数。</summary>
public partial class SyncProgressDialog : Window
{
    public SyncProgressDialog()
    {
        InitializeComponent();
        FlowDirection = L10n.LayoutDirection;
    }

    public void UpdateProgress(SyncProgress progress)
    {
        TxtMessage.Text = progress.Message;

        if (progress.Total < 0)
        {
            Bar.IsIndeterminate = true;
            TxtCount.Text = L10n.Get("ProgressCounting");
            return;
        }

        Bar.IsIndeterminate = false;
        Bar.Maximum = Math.Max(progress.Total, 1);
        Bar.Value = Math.Min(progress.Completed, progress.Total);
        TxtCount.Text = string.Format(L10n.Get("ProgressCount"), progress.Total - progress.Completed, progress.Total);
    }
}