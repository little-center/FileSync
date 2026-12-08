using System.Windows;
using System.Windows.Input;
using FileSync.Core;
using Renci.SshNet;

namespace FileSync.Ui;

/// <summary>浏览 SFTP 服务器上的目录，返回用户选定的远程路径。</summary>
public partial class RemoteBrowseDialog : Window
{
    private readonly SftpClient _client;
    private string _currentPath;

    public RemoteBrowseDialog(SftpClient client, string initialPath)
    {
        InitializeComponent();
        FlowDirection = L10n.LayoutDirection;
        _client = client;
        _currentPath = SftpFileProvider.NormalizeRoot(initialPath);
        TxtPath.Text = _currentPath;
    }

    public string SelectedPath => _currentPath;

    private void NavigateTo(string path)
    {
        var normalized = SftpFileProvider.NormalizeRoot(path);
        try
        {
            var directories = _client.ListDirectory(normalized)
                .Where(item => item.IsDirectory && item.Name != ".")
                .Select(item => item.Name)
                .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
                .ToList();

            _currentPath = normalized;
            TxtPath.Text = normalized;
            LstDirs.ItemsSource = directories;
            TxtStatus.Text = string.Format(L10n.Get("RemoteDirCount"), directories.Count);
        }
        catch (Exception ex)
        {
            TxtStatus.Text = L10n.Get("RemoteReadFailed") + ex.Message;
        }
    }

    private void BtnGo_Click(object sender, RoutedEventArgs e) => NavigateTo(TxtPath.Text);

    private void LstDirs_MouseDoubleClick(object sender, MouseButtonEventArgs e) => EnterSelected();

    private void LstDirs_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            EnterSelected();
        }
    }

    private void EnterSelected()
    {
        if (LstDirs.SelectedItem is not string name)
        {
            return;
        }

        if (name == "..")
        {
            var parent = _currentPath.TrimEnd('/');
            var index = parent.LastIndexOf('/');
            NavigateTo(index <= 0 ? "/" : parent[..index]);
            return;
        }

        NavigateTo(_currentPath == "/" ? "/" + name : _currentPath + "/" + name);
    }

    private void TxtPath_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            NavigateTo(TxtPath.Text);
        }
    }

    private void BtnOk_Click(object sender, RoutedEventArgs e)
    {
        if (LstDirs.SelectedItem is string name && name != "..")
        {
            _currentPath = _currentPath == "/" ? "/" + name : _currentPath + "/" + name;
        }

        DialogResult = true;
    }

    protected override void OnContentRendered(EventArgs e)
    {
        base.OnContentRendered(e);
        NavigateTo(_currentPath);
    }
}