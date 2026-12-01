using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FileSync.Core;
using Microsoft.Win32;

namespace FileSync.Ui;

public partial class MainWindow : Window
{
    private readonly ConfigStore _store = new();
    private SyncConfig? _current;
    private string _currentName = string.Empty;
    private bool _isNew;
    private bool _suppressSelection;
    private bool _busy;

    public MainWindow()
    {
        InitializeComponent();
        _store.Load();
        ReloadList(_store.Settings.LastConfigName);
    }

    private void ReloadList(string? selectName)
    {
        var configs = _store.LoadAll(out var warnings);
        _suppressSelection = true;
        LstConfigs.ItemsSource = configs;
        var target = configs.FirstOrDefault(c => string.Equals(c.Name, selectName, StringComparison.OrdinalIgnoreCase))
                     ?? configs.FirstOrDefault();
        LstConfigs.SelectedItem = target;
        _suppressSelection = false;

        TxtConfigDir.Text = $"新建目录：{_store.ConfigDirectory}\n索引文件：{ConfigStore.IndexFile}";
        if (target is null)
        {
            ClearForm();
        }
        else
        {
            ShowConfig(target.Config);
            _store.Settings.LastConfigName = target.Name;
            _store.SaveSettings();
        }

        foreach (var warning in warnings)
        {
            AppendLog("警告：" + warning);
        }
    }

    private void ClearForm()
    {
        _current = null;
        _currentName = string.Empty;
        _isNew = false;
        TxtName.Text = string.Empty;
        CmbLeftType.SelectedIndex = 0;
        CmbRightType.SelectedIndex = 0;
        foreach (var box in new[]
                 {
                     TxtLeftRoot, TxtLeftHost, TxtLeftUser, TxtLeftPass, TxtLeftKey, TxtLeftKeyPass,
                     TxtRightRoot, TxtRightHost, TxtRightUser, TxtRightPass, TxtRightKey, TxtRightKeyPass
                 })
        {
            box.Text = string.Empty;
        }

        TxtLeftPort.Text = "22";
        TxtRightPort.Text = "22";
        CmbDirection.SelectedIndex = 0;
        ChkDeleteExtraneous.IsChecked = true;
        TxtExcludes.Text = string.Empty;
        UpdateSftpPanels();
    }

    private void ShowConfig(SyncConfig config)
    {
        _current = config;
        _currentName = config.Name;
        _isNew = false;
        TxtName.Text = config.Name;
        LoadEndpoint(config.Left, CmbLeftType, TxtLeftRoot, TxtLeftHost, TxtLeftPort, TxtLeftUser, TxtLeftPass,
            TxtLeftKey, TxtLeftKeyPass);
        LoadEndpoint(config.Right, CmbRightType, TxtRightRoot, TxtRightHost, TxtRightPort, TxtRightUser, TxtRightPass,
            TxtRightKey, TxtRightKeyPass);
        CmbDirection.SelectedIndex = (int)config.Direction;
        ChkDeleteExtraneous.IsChecked = config.MirrorDeleteExtraneous;
        TxtExcludes.Text = string.Join(Environment.NewLine, config.Excludes);
        UpdateSftpPanels();
    }

    private static void LoadEndpoint(
        EndpointConfig endpoint,
        System.Windows.Controls.ComboBox type,
        System.Windows.Controls.TextBox root,
        System.Windows.Controls.TextBox host,
        System.Windows.Controls.TextBox port,
        System.Windows.Controls.TextBox user,
        System.Windows.Controls.TextBox password,
        System.Windows.Controls.TextBox key,
        System.Windows.Controls.TextBox keyPass)
    {
        type.SelectedIndex = endpoint.Type == EndpointType.Sftp ? 1 : 0;
        root.Text = endpoint.Root;
        host.Text = endpoint.Host ?? string.Empty;
        port.Text = (endpoint.Port <= 0 ? 22 : endpoint.Port).ToString();
        user.Text = endpoint.Username ?? string.Empty;
        password.Text = endpoint.Password ?? string.Empty;
        key.Text = endpoint.PrivateKeyPath ?? string.Empty;
        keyPass.Text = endpoint.PrivateKeyPassphrase ?? string.Empty;
    }

    private bool ReadInto(SyncConfig config, out string error)
    {
        error = string.Empty;
        var name = TxtName.Text.Trim();
        if (name.Length == 0)
        {
            error = "配置名称不能为空";
            return false;
        }

        config.Name = name;
        config.Left = ReadEndpoint(CmbLeftType, TxtLeftRoot, TxtLeftHost, TxtLeftPort, TxtLeftUser, TxtLeftPass,
            TxtLeftKey, TxtLeftKeyPass);
        config.Right = ReadEndpoint(CmbRightType, TxtRightRoot, TxtRightHost, TxtRightPort, TxtRightUser, TxtRightPass,
            TxtRightKey, TxtRightKeyPass);

        if (config.Left.Type == EndpointType.Local && config.Left.Root.Length == 0)
        {
            error = "请填写左端本地路径";
            return false;
        }

        if (config.Right.Type == EndpointType.Local && config.Right.Root.Length == 0)
        {
            error = "请填写右端本地路径";
            return false;
        }

        if (config.Left.Type == EndpointType.Sftp &&
            (string.IsNullOrEmpty(config.Left.Host) || string.IsNullOrEmpty(config.Left.Username)))
        {
            error = "左端 SFTP 需要主机和用户名";
            return false;
        }

        if (config.Right.Type == EndpointType.Sftp &&
            (string.IsNullOrEmpty(config.Right.Host) || string.IsNullOrEmpty(config.Right.Username)))
        {
            error = "右端 SFTP 需要主机和用户名";
            return false;
        }

        config.Direction = (SyncDirection)Math.Max(0, CmbDirection.SelectedIndex);
        config.MirrorDeleteExtraneous = ChkDeleteExtraneous.IsChecked == true;
        config.Excludes = TxtExcludes.Text
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();
        return true;
    }

    private static EndpointConfig ReadEndpoint(
        System.Windows.Controls.ComboBox type,
        System.Windows.Controls.TextBox root,
        System.Windows.Controls.TextBox host,
        System.Windows.Controls.TextBox port,
        System.Windows.Controls.TextBox user,
        System.Windows.Controls.TextBox password,
        System.Windows.Controls.TextBox key,
        System.Windows.Controls.TextBox keyPass)
    {
        int.TryParse(port.Text.Trim(), out var portNumber);
        return new EndpointConfig
        {
            Type = type.SelectedIndex == 1 ? EndpointType.Sftp : EndpointType.Local,
            Root = root.Text.Trim(),
            Host = NullIfEmpty(host.Text),
            Port = portNumber <= 0 ? 22 : portNumber,
            Username = NullIfEmpty(user.Text),
            Password = NullIfEmpty(password.Text),
            PrivateKeyPath = NullIfEmpty(key.Text),
            PrivateKeyPassphrase = NullIfEmpty(keyPass.Text)
        };
    }

    private static string? NullIfEmpty(string text)
    {
        var value = text.Trim();
        return value.Length == 0 ? null : value;
    }

    private bool SaveCurrent()
    {
        if (_current is null)
        {
            return false;
        }

        if (!ReadInto(_current, out var error))
        {
            MessageBox.Show(this, error, "无法保存", MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        string? targetDirectory = null;
        if (_isNew)
        {
            var dialog = new OpenFolderDialog
            {
                Title = "选择配置文件的保存位置",
                InitialDirectory = _store.ConfigDirectory
            };
            if (dialog.ShowDialog(this) != true)
            {
                return false;
            }

            targetDirectory = dialog.FolderName;
        }

        try
        {
            _store.Save(_current, _isNew ? null : _currentName, targetDirectory);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "保存失败", MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        _currentName = _current.Name;
        _isNew = false;
        var savedName = _current.Name;
        ReloadList(savedName);
        AppendLog($"已保存：{savedName}");
        return true;
    }

    private void LstConfigs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressSelection)
        {
            return;
        }

        if (LstConfigs.SelectedItem is ConfigSummary summary)
        {
            ShowConfig(summary.Config);
            _store.Settings.LastConfigName = summary.Name;
            _store.SaveSettings();
        }
        else
        {
            ClearForm();
        }
    }

    private async void LstConfigs_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (_suppressSelection)
        {
            return;
        }

        if (LstConfigs.SelectedItem is ConfigSummary)
        {
            await StartSyncAsync(true);
        }
    }

    private void LstConfigs_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(LstConfigs, (DependencyObject)e.OriginalSource) is ListBoxItem item)
        {
            item.IsSelected = true;
        }
    }

    private void ConfigMenu_Opened(object sender, RoutedEventArgs e)
    {
        if (LstConfigs.SelectedItem is not ConfigSummary && !_isNew)
        {
            ((ContextMenu)sender).IsOpen = false;
        }
    }

    private async void MenuSync_Click(object sender, RoutedEventArgs e) => await StartSyncAsync(false);

    private async void MenuSyncDryRun_Click(object sender, RoutedEventArgs e) => await StartSyncAsync(true);

    private void MenuSave_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
        {
            AppendLog("请先选择或新建配置");
            return;
        }

        SaveCurrent();
    }

    private void MenuProperties_Click(object sender, RoutedEventArgs e)
    {
        if (LstConfigs.SelectedItem is ConfigSummary summary)
        {
            ShowProperties(summary);
        }
    }

    private void ShowProperties(ConfigSummary summary)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(88) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void AddRow(string label, string value, bool copyable = false)
        {
            var row = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var caption = new TextBlock
            {
                Text = label,
                Margin = new Thickness(0, 6, 8, 6),
                Foreground = new SolidColorBrush(Color.FromRgb(0x66, 0x66, 0x66)),
                VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetRow(caption, row);
            Grid.SetColumn(caption, 0);
            grid.Children.Add(caption);

            FrameworkElement content;
            if (copyable)
            {
                content = new TextBox
                {
                    Text = value,
                    IsReadOnly = true,
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    TextWrapping = TextWrapping.Wrap,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0, 4, 0, 4),
                    VerticalAlignment = VerticalAlignment.Center
                };
            }
            else
            {
                content = new TextBlock
                {
                    Text = value,
                    TextWrapping = TextWrapping.Wrap,
                    Margin = new Thickness(0, 6, 0, 6),
                    VerticalAlignment = VerticalAlignment.Center
                };
            }

            Grid.SetRow(content, row);
            Grid.SetColumn(content, 1);
            grid.Children.Add(content);
        }

        AddRow("配置名", summary.Name);
        AddRow("存储路径", summary.Path, true);
        AddRow("创建时间", summary.CreatedText);
        AddRow("修改时间", summary.ModifiedText);

        var closeButton = new Button
        {
            Content = "关闭",
            Width = 84,
            Padding = new Thickness(0, 4, 0, 4),
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(0, 14, 0, 0),
            IsDefault = true,
            IsCancel = true
        };

        var root = new StackPanel { Margin = new Thickness(18) };
        root.Children.Add(grid);
        root.Children.Add(closeButton);

        var dialog = new Window
        {
            Title = "配置属性",
            Owner = this,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            SizeToContent = SizeToContent.Height,
            Width = 540,
            ResizeMode = ResizeMode.NoResize,
            ShowInTaskbar = false,
            Content = root
        };
        closeButton.Click += (_, _) => dialog.Close();
        dialog.ShowDialog();
    }

    private void CmbLeftType_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        UpdateSftpPanels();

    private void CmbRightType_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e) =>
        UpdateSftpPanels();

    private void UpdateSftpPanels()
    {
        if (PnlLeftSftp is null || PnlRightSftp is null)
        {
            return;
        }

        PnlLeftSftp.Visibility = CmbLeftType.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
        PnlRightSftp.Visibility = CmbRightType.SelectedIndex == 1 ? Visibility.Visible : Visibility.Collapsed;
    }

    private void BtnAddFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "选择配置文件",
            Filter = "配置文件 (*.json)|*.json|所有文件 (*.*)|*.*"
        };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var summary = _store.AddExistingFile(dialog.FileName);
            _current = null;
            _currentName = string.Empty;
            ReloadList(summary.Name);
            AppendLog($"已添加配置：{summary.Name}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "添加失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnLoadFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = "选择存放配置文件的文件夹" };
        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        try
        {
            var added = _store.AddFolder(dialog.FolderName, out var warnings);
            _current = null;
            _currentName = string.Empty;
            ReloadList(_store.Settings.LastConfigName);
            foreach (var warning in warnings)
            {
                AppendLog("警告：" + warning);
            }

            AppendLog($"从文件夹加载了 {added} 个配置：{dialog.FolderName}");
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "加载失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnNew_Click(object sender, RoutedEventArgs e)
    {
        // 新建配置先只存在于内存中，点击“保存配置”时再选择存放位置并写入索引。
        ClearForm();
        var name = UniqueName("新配置");
        _current = SyncConfig.CreateDefault(name);
        _currentName = string.Empty;
        _isNew = true;
        TxtName.Text = name;
        TxtName.Focus();
        TxtName.SelectAll();
        AppendLog("已新建配置草稿，填写路径后点击“保存配置”选择保存位置");
    }

    private string UniqueName(string baseName)
    {
        var name = baseName;
        var index = 2;
        while (_store.Exists(name))
        {
            name = baseName + index;
            index++;
        }

        return name;
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
        {
            return;
        }

        if (_isNew)
        {
            ClearForm();
            LstConfigs.SelectedItem = null;
            AppendLog("已放弃未保存的新配置");
            return;
        }

        if (MessageBox.Show(this, $"确定删除配置“{_current.Name}”？", "删除配置", MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _store.Delete(_current.Name);
            AppendLog($"已删除：{_current.Name}");
            _store.Settings.LastConfigName = null;
            _store.SaveSettings();
            _current = null;
            _currentName = string.Empty;
            ReloadList(string.Empty);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, "删除失败", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
        {
            AppendLog("请先选择或新建配置");
            return;
        }

        SaveCurrent();
    }

    private void BtnBrowseLeftRoot_Click(object sender, RoutedEventArgs e) => BrowseInto(TxtLeftRoot);

    private void BtnBrowseRightRoot_Click(object sender, RoutedEventArgs e) => BrowseInto(TxtRightRoot);

    private void BrowseInto(System.Windows.Controls.TextBox target)
    {
        var dialog = new OpenFolderDialog
        {
            Title = "选择文件夹",
            InitialDirectory = Directory.Exists(target.Text) ? target.Text : string.Empty
        };
        if (dialog.ShowDialog(this) == true)
        {
            target.Text = dialog.FolderName;
        }
    }

    private void BtnBrowseLeftKey_Click(object sender, RoutedEventArgs e) => BrowseKeyInto(TxtLeftKey);

    private void BtnBrowseRightKey_Click(object sender, RoutedEventArgs e) => BrowseKeyInto(TxtRightKey);

    private void BrowseKeyInto(System.Windows.Controls.TextBox target)
    {
        var dialog = new OpenFileDialog { Title = "选择私钥文件", Filter = "所有文件|*.*" };
        if (dialog.ShowDialog(this) == true)
        {
            target.Text = dialog.FileName;
        }
    }

    private void BtnFilter_Click(object sender, RoutedEventArgs e)
    {
        var patterns = TxtExcludes.Text
            .Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0);
        var dialog = new FilterDialog(patterns) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            TxtExcludes.Text = string.Join(Environment.NewLine, dialog.Patterns);
        }
    }

    private async void BtnSync_Click(object sender, RoutedEventArgs e) =>
        await StartSyncAsync(ChkDryRun.IsChecked == true);

    private async Task StartSyncAsync(bool dryRun)
    {
        if (_busy)
        {
            return;
        }

        if (_current is null)
        {
            MessageBox.Show(this, "请先选择配置", "提示", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!SaveCurrent())
        {
            return;
        }

        var config = _current;

        _busy = true;
        BtnSync.IsEnabled = false;
        BtnSave.IsEnabled = false;
        AppendLog(string.Empty);
        AppendLog($"===== {(dryRun ? "试运行" : "开始同步")}：{config.Name} =====");

        try
        {
            var report = await Task.Run(() => SyncEngine.RunAsync(config, dryRun, AppendLog));
            foreach (var warning in report.Warnings)
            {
                AppendLog("警告：" + warning);
            }

            foreach (var error in report.Errors)
            {
                AppendLog("错误：" + error);
            }

            AppendLog(report.Summary);
        }
        catch (Exception ex)
        {
            AppendLog("同步失败：" + ex.Message);
        }
        finally
        {
            _busy = false;
            BtnSync.IsEnabled = true;
            BtnSave.IsEnabled = true;
        }
    }

    private void AppendLog(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => AppendLog(line)));
            return;
        }

        TxtLog.AppendText(line + Environment.NewLine);
        TxtLog.ScrollToEnd();
    }
}