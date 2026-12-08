using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using FileSync.Core;
using Microsoft.Win32;

namespace FileSync.Ui;

public partial class MainWindow : Window
{

    private readonly ConfigStore _store = new();
    private readonly SftpServerStore _sftpServers = new();
    private SyncConfig? _current;
    private string _currentName = string.Empty;
    private string _activeName = string.Empty;
    private bool _isNew;
    private bool _suppressSelection;
    private bool _busy;
    private bool _dirty;
    private bool _loading;
    private EndpointConfig? _verifiedLeft;
    private EndpointConfig? _verifiedRight;

    /// <summary>每隔 3 分钟把尚未落盘的日志写入 logs 目录。</summary>
    private static readonly TimeSpan LogFlushInterval = TimeSpan.FromMinutes(3);

    /// <summary>尚未写入日志文件的日志内容。</summary>
    private readonly StringBuilder _pendingLog = new();

    public MainWindow()
    {
        InitializeComponent();
        DataObject.AddPastingHandler(TxtLeftPass, OnPasswordPasting);
        DataObject.AddPastingHandler(TxtLeftKeyPass, OnPasswordPasting);
        DataObject.AddPastingHandler(TxtRightPass, OnPasswordPasting);
        DataObject.AddPastingHandler(TxtRightKeyPass, OnPasswordPasting);
        HookDirtyTracking();
        CmbDirection.SelectionChanged += (_, _) => UpdateDirectionChecks();
        Closing += OnWindowClosing;
        _store.Load();
        _sftpServers.Load();
        L10n.Apply(_store.Settings.Language);
        FlowDirection = L10n.LayoutDirection;
        ApplySavedWindowSize();
        UpdateEndpointLabelWidth();
        ReloadList(_store.Settings.LastConfigName);
        UpdateDirectionChecks();

        var timer = new DispatcherTimer { Interval = LogFlushInterval };
        timer.Tick += (_, _) => FlushLog();
        timer.Start();
    }

    /// <summary>表单任何一项内容变化都视为未保存的修改。</summary>
    private void HookDirtyTracking()
    {
        foreach (var box in new[]
                 {
                     TxtName, TxtLeftRoot, TxtLeftHost, TxtLeftPort, TxtLeftUser, TxtLeftKey,
                     TxtRightRoot, TxtRightHost, TxtRightPort, TxtRightUser, TxtRightKey,
                     TxtExcludes1, TxtExcludes2
                 })
        {
            box.TextChanged += OnFieldTextChanged;
        }

        foreach (var password in new[] { TxtLeftPass, TxtLeftKeyPass, TxtRightPass, TxtRightKeyPass })
        {
            password.PasswordChanged += OnFieldChanged;
        }

        foreach (var combo in new[] { CmbLeftType, CmbRightType, CmbDirection })
        {
            combo.SelectionChanged += OnFieldChanged;
        }

        ChkDeleteExtraneous.Checked += OnFieldChanged;
        ChkDeleteExtraneous.Unchecked += OnFieldChanged;
    }

    private void OnFieldTextChanged(object sender, TextChangedEventArgs e) => MarkDirty();

    private void OnFieldChanged(object sender, RoutedEventArgs e) => MarkDirty();

    private void MarkDirty()
    {
        if (_loading || _dirty)
        {
            return;
        }

        _dirty = true;
        UpdateTitle();
    }

    private string DisplayName
    {
        get
        {
            var name = TxtName.Text.Trim();
            if (name.Length == 0)
            {
                name = _isNew ? L10n.Get("NewConfigName") : _currentName;
            }

            return name;
        }
    }

    private void UpdateTitle()
    {
        var name = DisplayName;
        var baseTitle = L10n.Get("AppTitle");
        Title = name.Length == 0 ? baseTitle : $"{baseTitle} - {name}";
        if (_dirty)
        {
            Title += " *";
        }
    }

    /// <summary>有未保存的修改时询问是否保存；返回 false 表示用户取消或保存失败，应放弃当前操作。</summary>
    private bool ConfirmSaveChanges()
    {
        if (!_dirty)
        {
            return true;
        }

        var result = MessageBox.Show(this, string.Format(L10n.Get("ConfirmSaveMessage"), DisplayName),
            L10n.Get("ConfirmSaveTitle"), MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        return result switch
        {
            MessageBoxResult.Yes => SaveCurrent(),
            MessageBoxResult.No => true,
            _ => false
        };
    }

    private void OnWindowClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        if (!ConfirmSaveChanges())
        {
            e.Cancel = true;
            return;
        }

        SaveWindowSize();
        FlushLog();
    }

    /// <summary>启动时把窗口调整为上次关闭时的大小。</summary>
    private void ApplySavedWindowSize()
    {
        var width = _store.Settings.WindowWidth;
        var height = _store.Settings.WindowHeight;
        if (width > 0 && height > 0)
        {
            Width = width;
            Height = height;
        }

        var configWidth = _store.Settings.ConfigListWidth;
        if (configWidth > 0)
        {
            ColConfigs.Width = new GridLength(configWidth);
        }
    }

    /// <summary>关闭时记录当前窗口大小；最大化时取还原后的尺寸。</summary>
    private void SaveWindowSize()
    {
        var bounds = WindowState == WindowState.Normal
            ? new Rect(Left, Top, Width, Height)
            : RestoreBounds;
        if (bounds.Width <= 0 || bounds.Height <= 0)
        {
            return;
        }

        if (ColConfigs.ActualWidth > 0)
        {
            _store.Settings.ConfigListWidth = ColConfigs.ActualWidth;
        }

        _store.Settings.WindowWidth = bounds.Width;
        _store.Settings.WindowHeight = bounds.Height;
        _store.SaveSettings();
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

        UpdateConfigDirText();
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
            AppendLog(L10n.Get("LogWarningPrefix") + warning);
        }
    }

    private void ClearForm()
    {
        _loading = true;
        _current = null;
        _currentName = string.Empty;
        _activeName = string.Empty;
        _isNew = false;
        TxtName.Text = string.Empty;
        CmbLeftType.SelectedIndex = 0;
        CmbRightType.SelectedIndex = 0;
        foreach (var box in new[]
                 {
                     TxtLeftRoot, TxtLeftHost, TxtLeftUser, TxtLeftKey,
                     TxtRightRoot, TxtRightHost, TxtRightUser, TxtRightKey
                 })
        {
            box.Text = string.Empty;
        }

        TxtLeftPass.Password = string.Empty;
        TxtLeftKeyPass.Password = string.Empty;
        TxtRightPass.Password = string.Empty;
        TxtRightKeyPass.Password = string.Empty;

        TxtLeftPort.Text = "22";
        TxtRightPort.Text = "22";
        CmbDirection.SelectedIndex = 0;
        ChkDeleteExtraneous.IsChecked = true;
        TxtExcludes1.Text = string.Empty;
        TxtExcludes2.Text = string.Empty;
        ResetConnectionState();
        UpdateSftpPanels();
        _loading = false;
        _dirty = false;
        UpdateTitle();
    }

    private void ShowConfig(SyncConfig config)
    {
        _loading = true;
        _current = config;
        _currentName = config.Name;
        _activeName = config.Name;
        _isNew = false;
        TxtName.Text = config.Name;
        LoadEndpoint(config.Left, CmbLeftType, TxtLeftRoot, TxtLeftHost, TxtLeftPort, TxtLeftUser, TxtLeftPass,
            TxtLeftKey, TxtLeftKeyPass);
        LoadEndpoint(config.Right, CmbRightType, TxtRightRoot, TxtRightHost, TxtRightPort, TxtRightUser, TxtRightPass,
            TxtRightKey, TxtRightKeyPass);
        CmbDirection.SelectedIndex = (int)config.Direction;
        ChkDeleteExtraneous.IsChecked = config.MirrorDeleteExtraneous;
        TxtExcludes1.Text = string.Join(Environment.NewLine, config.Left.Excludes);
        TxtExcludes2.Text = string.Join(Environment.NewLine, config.Right.Excludes);
        ResetConnectionState();
        UpdateSftpPanels();
        _loading = false;
        _dirty = false;
        UpdateTitle();
    }

    private static void LoadEndpoint(
        EndpointConfig endpoint,
        ComboBox type,
        TextBox root,
        TextBox host,
        TextBox port,
        TextBox user,
        PasswordBox password,
        TextBox key,
        PasswordBox keyPass)
    {
        type.SelectedIndex = endpoint.Type == EndpointType.Sftp ? 1 : 0;
        root.Text = endpoint.Root;
        host.Text = endpoint.Host ?? string.Empty;
        port.Text = (endpoint.Port <= 0 ? 22 : endpoint.Port).ToString();
        user.Text = endpoint.Username ?? string.Empty;
        password.Password = endpoint.Password ?? string.Empty;
        key.Text = endpoint.PrivateKeyPath ?? string.Empty;
        keyPass.Password = endpoint.PrivateKeyPassphrase ?? string.Empty;
    }

    private bool ReadInto(SyncConfig config, out string error)
    {
        error = string.Empty;
        var name = TxtName.Text.Trim();
        if (name.Length == 0)
        {
            error = L10n.Get("ValidationNameEmpty");
            return false;
        }

        config.Name = name;
        config.Left = ReadEndpoint(CmbLeftType, TxtLeftRoot, TxtLeftHost, TxtLeftPort, TxtLeftUser, TxtLeftPass,
            TxtLeftKey, TxtLeftKeyPass);
        config.Right = ReadEndpoint(CmbRightType, TxtRightRoot, TxtRightHost, TxtRightPort, TxtRightUser, TxtRightPass,
            TxtRightKey, TxtRightKeyPass);

        if (config.Left.Type == EndpointType.Local && config.Left.Root.Length == 0)
        {
            error = L10n.Get("ValidationLeftRootEmpty");
            return false;
        }

        if (config.Right.Type == EndpointType.Local && config.Right.Root.Length == 0)
        {
            error = L10n.Get("ValidationRightRootEmpty");
            return false;
        }

        if (config.Left.Type == EndpointType.Sftp &&
            (string.IsNullOrEmpty(config.Left.Host) || string.IsNullOrEmpty(config.Left.Username)))
        {
            error = L10n.Get("ValidationLeftSftpIncomplete");
            return false;
        }

        if (config.Right.Type == EndpointType.Sftp &&
            (string.IsNullOrEmpty(config.Right.Host) || string.IsNullOrEmpty(config.Right.Username)))
        {
            error = L10n.Get("ValidationRightSftpIncomplete");
            return false;
        }

        config.Direction = (SyncDirection)Math.Max(0, CmbDirection.SelectedIndex);
        config.MirrorDeleteExtraneous = ChkDeleteExtraneous.IsChecked == true;
        config.Left.Excludes = SplitPatterns(TxtExcludes1.Text);
        config.Right.Excludes = SplitPatterns(TxtExcludes2.Text);
        return true;
    }

    private static List<string> SplitPatterns(string text) =>
        text.Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.Length > 0)
            .ToList();

    private static EndpointConfig ReadEndpoint(
        ComboBox type,
        TextBox root,
        TextBox host,
        TextBox port,
        TextBox user,
        PasswordBox password,
        TextBox key,
        PasswordBox keyPass)
    {
        int.TryParse(port.Text.Trim(), out var portNumber);
        return new EndpointConfig
        {
            Type = type.SelectedIndex == 1 ? EndpointType.Sftp : EndpointType.Local,
            Root = root.Text.Trim(),
            Host = NullIfEmpty(host.Text),
            Port = portNumber <= 0 ? 22 : portNumber,
            Username = NullIfEmpty(user.Text),
            Password = NullIfEmpty(password.Password),
            PrivateKeyPath = NullIfEmpty(key.Text),
            PrivateKeyPassphrase = NullIfEmpty(keyPass.Password)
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
            MessageBox.Show(this, error, L10n.Get("CannotSaveTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return false;
        }

        string? targetDirectory = null;
        if (_isNew)
        {
            var dialog = new OpenFolderDialog
            {
                Title = L10n.Get("SelectConfigSaveLocation"),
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
            MessageBox.Show(this, ex.Message, L10n.Get("SaveFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }

        _currentName = _current.Name;
        _isNew = false;
        var savedName = _current.Name;
        _dirty = false;
        ReloadList(savedName);
        AppendLog(string.Format(L10n.Get("LogSaved"), savedName));
        return true;
    }

    private void LstConfigs_SelectionChanged(object sender, System.Windows.Controls.SelectionChangedEventArgs e)
    {
        if (_suppressSelection)
        {
            return;
        }

        var requestedName = (LstConfigs.SelectedItem as ConfigSummary)?.Name;

        // 切换前先处理未保存的修改；取消或保存失败则退回原选择
        if (!ConfirmSaveChanges())
        {
            SelectByName(_activeName);
            return;
        }

        // 保存会重建列表，按名称重新定位目标
        var summary = requestedName is null ? null : FindByName(requestedName);
        if (summary is null)
        {
            SelectByName(string.Empty);
            ClearForm();
            return;
        }

        if (!ReferenceEquals(LstConfigs.SelectedItem, summary))
        {
            SelectByName(summary.Name);
        }

        ShowConfig(summary.Config);
        _store.Settings.LastConfigName = summary.Name;
        _store.SaveSettings();
    }

    private ConfigSummary? FindByName(string name) =>
        (LstConfigs.ItemsSource as IEnumerable<ConfigSummary>)?
            .FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    private void SelectByName(string name)
    {
        _suppressSelection = true;
        LstConfigs.SelectedItem = name.Length == 0 ? null : FindByName(name);
        _suppressSelection = false;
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
        var config = (LstConfigs.SelectedItem as ConfigSummary)?.Config;
        if (config is null)
        {
            if (!_isNew)
            {
                ((ContextMenu)sender).IsOpen = false;
                return;
            }

            config = _current;
        }

        var showLeft = config?.Left.Type == EndpointType.Local;
        var showRight = config?.Right.Type == EndpointType.Local;
        MenuOpenLeft.Visibility = showLeft ? Visibility.Visible : Visibility.Collapsed;
        MenuOpenRight.Visibility = showRight ? Visibility.Visible : Visibility.Collapsed;
        SepOpenPath.Visibility = showLeft || showRight ? Visibility.Visible : Visibility.Collapsed;
    }

    private async void MenuSync_Click(object sender, RoutedEventArgs e) => await StartSyncAsync(true);

    private async void MenuSyncDryRun_Click(object sender, RoutedEventArgs e) => await StartSyncAsync(false);

    private void MenuSave_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
        {
            AppendLog(L10n.Get("LogSelectConfigFirst"));
            return;
        }

        SaveCurrent();
    }

    private void MenuDuplicate_Click(object sender, RoutedEventArgs e)
    {
        if (LstConfigs.SelectedItem is not ConfigSummary summary)
        {
            return;
        }

        try
        {
            var copy = _store.Duplicate(summary.Name);
            ReloadList(copy.Name);
            AppendLog(string.Format(L10n.Get("LogDuplicated"), summary.Name, copy.Name));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L10n.Get("DuplicateConfigTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void MenuOpenLeft_Click(object sender, RoutedEventArgs e) => OpenEndpointPath(true);

    private void MenuOpenRight_Click(object sender, RoutedEventArgs e) => OpenEndpointPath(false);

    private void OpenEndpointPath(bool left)
    {
        var config = (LstConfigs.SelectedItem as ConfigSummary)?.Config ?? (_isNew ? _current : null);
        var root = left ? config?.Left.Root : config?.Right.Root;
        if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
        {
            MessageBox.Show(this, L10n.Get("PathNotFound"), L10n.Get("OpenPathTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{root}\"") { UseShellExecute = true });
    }

    private void MenuProperties_Click(object sender, RoutedEventArgs e)
    {
        if (LstConfigs.SelectedItem is ConfigSummary summary)
        {
            ShowProperties(summary);
        }
    }

    private void MenuExit_Click(object sender, RoutedEventArgs e) => Close();

    private void MenuBrowseLeft_Click(object sender, RoutedEventArgs e) => BrowseRoot(true);

    private void MenuBrowseRight_Click(object sender, RoutedEventArgs e) => BrowseRoot(false);

    /// <summary>由菜单选择同步方式，与「同步方向」下拉框保持一致。</summary>
    private void MenuDirection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string tag } || !int.TryParse(tag, out var index))
        {
            return;
        }

        CmbDirection.SelectedIndex = index;
        UpdateDirectionChecks();
        UpdateLanguageChecks();
    }

    /// <summary>让菜单中的勾选状态与当前同步方向一致。</summary>
    private void UpdateDirectionChecks()
    {
        if (MenuDirTwoWay is null)
        {
            return;
        }

        var index = CmbDirection.SelectedIndex;
        MenuDirTwoWay.IsChecked = index == 0;
        MenuDirLeftToRight.IsChecked = index == 1;
        MenuDirRightToLeft.IsChecked = index == 2;
    }

    private void MenuOpenDataDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ConfigStore.AppDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ConfigStore.AppDirectory}\"") { UseShellExecute = true });
    }

    private void MenuOpenLogDir_Click(object sender, RoutedEventArgs e)
    {
        Directory.CreateDirectory(ConfigStore.LogDirectory);
        Process.Start(new ProcessStartInfo("explorer.exe", $"\"{ConfigStore.LogDirectory}\"") { UseShellExecute = true });
    }

    /// <summary>删除全部已保存的 SFTP 服务端记录。</summary>
    private void MenuClearSftpServers_Click(object sender, RoutedEventArgs e)
    {
        if (_sftpServers.Entries.Count == 0)
        {
            MessageBox.Show(this, L10n.Get("ClearSftpServersEmpty"), L10n.Get("ClearSftpServersTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (MessageBox.Show(this, L10n.Get("ClearSftpServersConfirm"), L10n.Get("ClearSftpServersTitle"),
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        _sftpServers.Clear();
        UpdateSftpConnectMenus();
        AppendLog(L10n.Get("LogSftpServersCleared"));
    }

    private void MenuAbout_Click(object sender, RoutedEventArgs e)
    {
        var version = typeof(MainWindow).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";
        var message = new StringBuilder()
            .AppendLine(L10n.Get("AppTitle"))
            .AppendLine(string.Format(L10n.Get("AboutVersion"), version))
            .AppendLine()
            .AppendLine(string.Format(L10n.Get("AboutDataDir"), ConfigStore.AppDirectory))
            .AppendLine(string.Format(L10n.Get("AboutLogDir"), ConfigStore.LogDirectory))
            .ToString();
        MessageBox.Show(this, message, L10n.Get("MnuAbout"), MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void ShowProperties(ConfigSummary summary)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto, MinWidth = 88 });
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

        AddRow(L10n.Get("PropName"), summary.Name);
        AddRow(L10n.Get("PropPath"), summary.Path, true);
        AddRow(L10n.Get("PropCreated"), summary.CreatedText);
        AddRow(L10n.Get("PropModified"), summary.ModifiedText);

        var closeButton = new Button
        {
            Content = L10n.Get("BtnClose"),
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
            Title = L10n.Get("PropertiesTitle"),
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
        UpdateBrowseState();

        // 从 SFTP 切换到本地时，无需保留连接状态
        if (CmbLeftType.SelectedIndex == 0)
        {
            _verifiedLeft = null;
        }

        if (CmbRightType.SelectedIndex == 0)
        {
            _verifiedRight = null;
        }

        UpdateSftpConnectMenus();
        UpdateConnectionStatus();
    }

    /// <summary>按已保存的 SFTP 服务端重建「①连接到… / ②连接到…」子菜单，只在对应端为 SFTP 时显示。</summary>
    private void UpdateSftpConnectMenus()
    {
        if (MenuConnectLeft is null || MenuConnectRight is null || SepSftpConnect is null)
        {
            return;
        }

        var entries = _sftpServers.Entries
            .OrderByDescending(e => e.LastUsedUtc)
            .ThenBy(e => e.Label, StringComparer.CurrentCultureIgnoreCase)
            .ToList();

        MenuConnectLeft.Items.Clear();
        MenuConnectRight.Items.Clear();
        foreach (var entry in entries)
        {
            MenuConnectLeft.Items.Add(CreateSftpServerMenuItem(true, entry));
            MenuConnectRight.Items.Add(CreateSftpServerMenuItem(false, entry));
        }

        var showLeft = CmbLeftType.SelectedIndex == 1 && entries.Count > 0;
        var showRight = CmbRightType.SelectedIndex == 1 && entries.Count > 0;
        MenuConnectLeft.Visibility = showLeft ? Visibility.Visible : Visibility.Collapsed;
        MenuConnectRight.Visibility = showRight ? Visibility.Visible : Visibility.Collapsed;
        SepSftpConnect.Visibility = showLeft || showRight ? Visibility.Visible : Visibility.Collapsed;
    }

    private MenuItem CreateSftpServerMenuItem(bool left, SftpServerEntry entry)
    {
        var item = new MenuItem { Header = entry.Label, Tag = entry };
        item.Click += async (_, _) => await ConnectSftpServerAsync(left, entry);
        return item;
    }

    /// <summary>把已保存的服务端参数填到对应一端的输入框，并立即执行一次连接检查。</summary>
    private async Task ConnectSftpServerAsync(bool left, SftpServerEntry entry)
    {
        (left ? CmbLeftType : CmbRightType).SelectedIndex = 1;
        (left ? TxtLeftHost : TxtRightHost).Text = entry.Host;
        (left ? TxtLeftPort : TxtRightPort).Text = (entry.Port <= 0 ? 22 : entry.Port).ToString();
        (left ? TxtLeftUser : TxtRightUser).Text = entry.Username;
        (left ? TxtLeftPass : TxtRightPass).Password = entry.Password ?? string.Empty;
        (left ? TxtLeftKey : TxtRightKey).Text = entry.PrivateKeyPath ?? string.Empty;
        (left ? TxtLeftKeyPass : TxtRightKeyPass).Password = entry.PrivateKeyPassphrase ?? string.Empty;

        await TestConnectionAsync(left);
    }

    private void ResetConnectionState()
    {
        _verifiedLeft = null;
        _verifiedRight = null;
        UpdateConnectionStatus();
    }

    private void InvalidateLeftConnection()
    {
        if (TxtLeftStatus is null)
        {
            return;
        }

        _verifiedLeft = null;
        UpdateConnectionStatus();
    }

    private void InvalidateRightConnection()
    {
        if (TxtRightStatus is null)
        {
            return;
        }

        _verifiedRight = null;
        UpdateConnectionStatus();
    }

    private void UpdateConnectionStatus()
    {
        if (TxtLeftStatus is null || TxtRightStatus is null)
        {
            return;
        }

        SetStatus(TxtLeftStatus, _verifiedLeft, L10n.Get("StatusDisconnected"));
        SetStatus(TxtRightStatus, _verifiedRight, L10n.Get("StatusDisconnected"));
        UpdateBrowseState();
    }

    private static void SetStatus(TextBlock target, EndpointConfig? verified, string idleText)
    {
        if (verified is null)
        {
            target.Text = idleText;
            target.Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99));
        }
        else
        {
            target.Text = L10n.Get("StatusConnected");
            target.Foreground = new SolidColorBrush(Color.FromRgb(0x2E, 0x7D, 0x32));
        }
    }

    private void UpdateBrowseState()
    {
        if (BtnLeftRootBrowse is null || BtnRightRootBrowse is null)
        {
            return;
        }

        // 远程类型且尚未连接时，浏览按钮不可用
        var leftEnabled = CmbLeftType.SelectedIndex == 0 || _verifiedLeft is not null;
        var rightEnabled = CmbRightType.SelectedIndex == 0 || _verifiedRight is not null;
        BtnLeftRootBrowse.IsEnabled = leftEnabled;
        BtnRightRootBrowse.IsEnabled = rightEnabled;

        // 菜单中的「浏览①/②路径」与对应按钮保持同样的可用状态
        if (MenuBrowseLeft is not null && MenuBrowseRight is not null)
        {
            MenuBrowseLeft.IsEnabled = leftEnabled;
            MenuBrowseRight.IsEnabled = rightEnabled;
        }
    }

    private void LeftSftpField_Changed(object sender, TextChangedEventArgs e) => InvalidateLeftConnection();

    private void RightSftpField_Changed(object sender, TextChangedEventArgs e) => InvalidateRightConnection();

    private void LeftPassword_Changed(object sender, RoutedEventArgs e) => InvalidateLeftConnection();

    private void RightPassword_Changed(object sender, RoutedEventArgs e) => InvalidateRightConnection();

    /// <summary>密码框只接受 ASCII 可打印字符（数字、英文、符号），拒绝中文等输入。</summary>
    private void PasswordBox_PreviewTextInput(object sender, TextCompositionEventArgs e) =>
        e.Handled = e.Text.Any(c => c < 0x21 || c > 0x7E);

    /// <summary>密码框禁用输入法组字，避免中文进入。</summary>
    private void PasswordBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed)
        {
            e.Handled = true;
        }
    }

    private void OnPasswordPasting(object sender, DataObjectPastingEventArgs e)
    {
        if (!e.DataObject.GetDataPresent(typeof(string)))
        {
            e.CancelCommand();
            return;
        }

        var text = e.DataObject.GetData(typeof(string)) as string ?? string.Empty;
        if (text.Any(c => c < 0x21 || c > 0x7E))
        {
            e.CancelCommand();
        }
    }

    private void BtnFilterToggle_Click(object sender, RoutedEventArgs e)
    {
        var expand = GrpFilter.Visibility != Visibility.Visible;
        GrpFilter.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        BtnFilterToggle.Content = L10n.Get(expand ? "FilterToggleCollapse" : "FilterToggleExpand");
    }

    private void BtnLeftSftpToggle_Click(object sender, RoutedEventArgs e) => ToggleSftpDetail(true);

    private void BtnRightSftpToggle_Click(object sender, RoutedEventArgs e) => ToggleSftpDetail(false);

    /// <summary>展开或收起 SFTP 区域中用户名以下的密码、私钥等控件。</summary>
    private void ToggleSftpDetail(bool left)
    {
        var detail = left ? PnlLeftSftpDetail : PnlRightSftpDetail;
        var expand = detail.Visibility != Visibility.Visible;
        detail.Visibility = expand ? Visibility.Visible : Visibility.Collapsed;
        UpdateEndpointLabelWidth();
        UpdateSftpToggleText(left);
    }

    /// <summary>按展开状态设置「展开密码与私钥 / 收起密码与私钥」的文本。</summary>
    private void UpdateSftpToggleText(bool left)
    {
        var detail = left ? PnlLeftSftpDetail : PnlRightSftpDetail;
        var toggle = left ? BtnLeftSftpToggle : BtnRightSftpToggle;
        toggle.Content = L10n.Get(detail.Visibility == Visibility.Visible ? "SftpDetailCollapse" : "SftpDetailExpand");
    }

    /// <summary>把配置目录提示按当前语言重写。</summary>
    private void UpdateConfigDirText() =>
        TxtConfigDir.Text = $"{L10n.Get("ConfigDirNew")}{_store.ConfigDirectory}{Environment.NewLine}{L10n.Get("ConfigDirIndex")}{ConfigStore.IndexFile}";

    /// <summary>按当前语言与 SFTP 明细的展开状态调整端点标签列宽，展开时放宽、折叠时收窄。</summary>
    private void UpdateEndpointLabelWidth()
    {
        if (ColLeftLabel is null)
        {
            return;
        }

        var expanded = PnlLeftSftpDetail.Visibility == Visibility.Visible
                       || PnlRightSftpDetail.Visibility == Visibility.Visible;

        var keys = expanded
            ? new[] { "LblType", "LblRootPath", "LblHost", "LblUser", "LblPassword", "LblPrivateKey", "LblKeyPassphrase" }
            : new[] { "LblType", "LblRootPath", "LblHost", "LblUser" };

        var widest = 0.0;
        foreach (var key in keys)
        {
            var probe = new TextBlock { Text = L10n.Get(key), FontSize = FontSize };
            probe.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            widest = Math.Max(widest, probe.DesiredSize.Width);
        }

        var width = new GridLength(Math.Max(76, Math.Ceiling(widest) + 2));
        foreach (var column in new[]
                 {
                     ColLeftLabel, ColLeftSftpLabel, ColLeftDetailLabel,
                     ColRightLabel, ColRightSftpLabel, ColRightDetailLabel
                 })
        {
            if (column is not null)
            {
                column.Width = width;
            }
        }
    }

    /// <summary>切换语言后刷新代码中设置的文本。</summary>
    private void RefreshLocalizedTexts()
    {
        UpdateTitle();
        UpdateEndpointLabelWidth();
        UpdateConnectionStatus();
        BtnFilterToggle.Content = L10n.Get(GrpFilter.Visibility == Visibility.Visible ? "FilterToggleCollapse" : "FilterToggleExpand");
        UpdateSftpToggleText(true);
        UpdateSftpToggleText(false);
        UpdateConfigDirText();
    }

    /// <summary>让语言子菜单的勾选状态与当前语言一致。</summary>
    private void UpdateLanguageChecks()
    {
        foreach (var item in MenuLanguage.Items)
        {
            if (item is MenuItem { Tag: string language } menuItem)
            {
                menuItem.IsChecked = string.Equals(language, L10n.Current, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    /// <summary>切换界面语言，并把选择写入全局设置。</summary>
    private void MenuLanguage_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem { Tag: string language })
        {
            return;
        }

        if (!string.Equals(L10n.Current, language, StringComparison.OrdinalIgnoreCase))
        {
            L10n.Apply(language);
            _store.Settings.Language = L10n.Current;
            _store.SaveSettings();
        }

        UpdateLanguageChecks();
        RefreshLocalizedTexts();
    }

    private async void BtnTestLeft_Click(object sender, RoutedEventArgs e) => await TestConnectionAsync(true);

    private async void BtnTestRight_Click(object sender, RoutedEventArgs e) => await TestConnectionAsync(false);

    private async Task TestConnectionAsync(bool left)
    {
        var endpoint = ReadEndpoint(
            left ? CmbLeftType : CmbRightType,
            left ? TxtLeftRoot : TxtRightRoot,
            left ? TxtLeftHost : TxtRightHost,
            left ? TxtLeftPort : TxtRightPort,
            left ? TxtLeftUser : TxtRightUser,
            left ? TxtLeftPass : TxtRightPass,
            left ? TxtLeftKey : TxtRightKey,
            left ? TxtLeftKeyPass : TxtRightKeyPass);

        var side = L10n.Get(left ? "HeaderSide1" : "HeaderSide2");
        var button = left ? BtnTestLeft : BtnTestRight;
        var status = left ? TxtLeftStatus : TxtRightStatus;

        if (endpoint.Type != EndpointType.Sftp)
        {
            MessageBox.Show(this, string.Format(L10n.Get("TestLocalNotNeeded"), side), L10n.Get("HintTitle"),
                MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (string.IsNullOrWhiteSpace(endpoint.Host) || string.IsNullOrWhiteSpace(endpoint.Username))
        {
            MessageBox.Show(this, string.Format(L10n.Get("TestNeedHostUser"), side), L10n.Get("HintTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        if (string.IsNullOrEmpty(endpoint.Password) && string.IsNullOrWhiteSpace(endpoint.PrivateKeyPath))
        {
            MessageBox.Show(this, string.Format(L10n.Get("TestNeedCredential"), side), L10n.Get("HintTitle"),
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        button.IsEnabled = false;
        status.Text = L10n.Get("StatusConnecting");
        status.Foreground = new SolidColorBrush(Color.FromRgb(0x99, 0x99, 0x99));
        AppendLog(string.Format(L10n.Get("LogConnecting"), side, endpoint.Host, endpoint.Port));

        try
        {
            var workingDirectory = await Task.Run(() =>
            {
                using var client = SftpFileProvider.CreateClient(endpoint);
                client.Connect();
                return client.WorkingDirectory;
            });

            if (left)
            {
                _verifiedLeft = endpoint;
            }
            else
            {
                _verifiedRight = endpoint;
            }

            // 连接成功即记下该服务端，之后可从「①/② 连接到…」菜单直接选用
            _sftpServers.Remember(endpoint);
            UpdateSftpConnectMenus();

            AppendLog(string.Format(L10n.Get("LogConnected"), side, workingDirectory));
        }
        catch (Exception ex)
        {
            if (left)
            {
                _verifiedLeft = null;
            }
            else
            {
                _verifiedRight = null;
            }

            AppendLog(string.Format(L10n.Get("ConnectFailedMessage"), side, ex.Message));
            MessageBox.Show(this, string.Format(L10n.Get("ConnectFailedMessage"), side, ex.Message),
                L10n.Get("ConnectFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            button.IsEnabled = true;
            UpdateConnectionStatus();
        }
    }

    private void BtnAddFile_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = L10n.Get("SelectConfigFileTitle"),
            Filter = L10n.Get("ConfigFileFilter")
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
            AppendLog(string.Format(L10n.Get("LogAddedConfig"), summary.Name));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L10n.Get("AddFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnLoadFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = L10n.Get("SelectConfigFolderTitle") };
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
                AppendLog(L10n.Get("LogWarningPrefix") + warning);
            }

            AppendLog(string.Format(L10n.Get("LogFolderLoaded"), added, dialog.FolderName));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L10n.Get("LoadFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnNew_Click(object sender, RoutedEventArgs e)
    {
        // 新建配置先只存在于内存中，点击“保存配置”时再选择存放位置并写入索引。
        ClearForm();
        var name = UniqueName(L10n.Get("NewConfigName"));
        _current = SyncConfig.CreateDefault(name);
        _currentName = string.Empty;
        _isNew = true;
        TxtName.Text = name;
        TxtName.Focus();
        TxtName.SelectAll();
        AppendLog(L10n.Get("LogNewDraft"));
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
            AppendLog(L10n.Get("LogDiscardedDraft"));
            return;
        }

        if (MessageBox.Show(this, string.Format(L10n.Get("RemoveConfirmMessage"), _current.Name, Environment.NewLine),
                L10n.Get("RemoveConfigTitle"), MessageBoxButton.YesNo,
                MessageBoxImage.Question) != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            _store.Delete(_current.Name);
            AppendLog(string.Format(L10n.Get("LogRemoved"), _current.Name));
            _store.Settings.LastConfigName = null;
            _store.SaveSettings();
            _current = null;
            _currentName = string.Empty;
            ReloadList(string.Empty);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, ex.Message, L10n.Get("RemoveFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        if (_current is null)
        {
            AppendLog(L10n.Get("LogSelectConfigFirst"));
            return;
        }

        SaveCurrent();
    }

    private void BtnBrowseLeftRoot_Click(object sender, RoutedEventArgs e) => BrowseRoot(true);

    private void BtnBrowseRightRoot_Click(object sender, RoutedEventArgs e) => BrowseRoot(false);

    private void BrowseRoot(bool left)
    {
        var rootBox = left ? TxtLeftRoot : TxtRightRoot;
        var isSftp = (left ? CmbLeftType : CmbRightType).SelectedIndex == 1;

        if (!isSftp)
        {
            BrowseInto(rootBox);
            return;
        }

        // 未成功连接远程服务器时，点击浏览不产生任何效果
        var verified = left ? _verifiedLeft : _verifiedRight;
        if (verified is null)
        {
            return;
        }

        try
        {
            using var client = SftpFileProvider.CreateClient(verified);
            client.Connect();
            var dialog = new RemoteBrowseDialog(client, rootBox.Text) { Owner = this };
            if (dialog.ShowDialog() == true)
            {
                rootBox.Text = dialog.SelectedPath;
            }
        }
        catch (Exception ex)
        {
            if (left)
            {
                _verifiedLeft = null;
            }
            else
            {
                _verifiedRight = null;
            }

            UpdateConnectionStatus();
            AppendLog(string.Format(L10n.Get("LogOpenRemoteFailed"), ex.Message));
            MessageBox.Show(this, string.Format(L10n.Get("RemoteConnectFailedMessage"), ex.Message),
                L10n.Get("ConnectFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BrowseInto(System.Windows.Controls.TextBox target)
    {
        var dialog = new OpenFolderDialog
        {
            Title = L10n.Get("SelectFolderTitle"),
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
        var dialog = new OpenFileDialog { Title = L10n.Get("SelectKeyFileTitle"), Filter = L10n.Get("AllFilesFilter") };
        if (dialog.ShowDialog(this) == true)
        {
            target.Text = dialog.FileName;
        }
    }

    private void BtnFilter1_Click(object sender, RoutedEventArgs e) => EditFilter(TxtExcludes1);

    private void BtnFilter2_Click(object sender, RoutedEventArgs e) => EditFilter(TxtExcludes2);

    private void EditFilter(System.Windows.Controls.TextBox target)
    {
        var patterns = SplitPatterns(target.Text);
        var dialog = new FilterDialog(patterns) { Owner = this };
        if (dialog.ShowDialog() == true)
        {
            target.Text = string.Join(Environment.NewLine, dialog.Patterns);
        }
    }

    /// <summary>交换 ① 与 ② 的全部内容：路径、SFTP 参数（主机、端口、用户名、密码、私钥）与过滤规则。</summary>
    private void BtnSwap_Click(object sender, RoutedEventArgs e)
    {
        var first = ReadEndpoint(CmbLeftType, TxtLeftRoot, TxtLeftHost, TxtLeftPort, TxtLeftUser, TxtLeftPass,
            TxtLeftKey, TxtLeftKeyPass);
        var second = ReadEndpoint(CmbRightType, TxtRightRoot, TxtRightHost, TxtRightPort, TxtRightUser, TxtRightPass,
            TxtRightKey, TxtRightKeyPass);
        var firstExcludes = TxtExcludes1.Text;
        var secondExcludes = TxtExcludes2.Text;

        LoadEndpoint(second, CmbLeftType, TxtLeftRoot, TxtLeftHost, TxtLeftPort, TxtLeftUser, TxtLeftPass,
            TxtLeftKey, TxtLeftKeyPass);
        LoadEndpoint(first, CmbRightType, TxtRightRoot, TxtRightHost, TxtRightPort, TxtRightUser, TxtRightPass,
            TxtRightKey, TxtRightKeyPass);
        TxtExcludes1.Text = secondExcludes;
        TxtExcludes2.Text = firstExcludes;

        ResetConnectionState();
        UpdateSftpPanels();
        AppendLog(L10n.Get("LogSwapped"));
    }

    private async void BtnScan_Click(object sender, RoutedEventArgs e) => await StartSyncAsync(false);

    private async void BtnSync_Click(object sender, RoutedEventArgs e) => await StartSyncAsync(true);

    /// <summary>扫描并弹出同步计划；execute 为 true 时确认后执行同步，否则确认只关闭窗口。</summary>
    private async Task StartSyncAsync(bool execute)
    {
        if (_busy)
        {
            return;
        }

        if (_current is null)
        {
            MessageBox.Show(this, L10n.Get("SelectConfigFirstHint"), L10n.Get("HintTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }

        if (!SaveCurrent())
        {
            return;
        }

        var config = _current;

        if (!await ConfirmPreviewAsync(config))
        {
            return;
        }

        if (!execute)
        {
            AppendLog(L10n.Get("LogPreviewConfirmed"));
            return;
        }

        await ExecuteSyncAsync(config);
    }

    /// <summary>扫描两端并弹出计划预览；返回 true 表示用户确认。</summary>
    private async Task<bool> ConfirmPreviewAsync(SyncConfig config)
    {
        _busy = true;
        BtnScan.IsEnabled = false;
        BtnSync.IsEnabled = false;
        BtnSave.IsEnabled = false;
        AppendLog(string.Empty);
        AppendLog(string.Format(L10n.Get("LogPreviewHeader"), config.Name));

        try
        {
            var items = await Task.Run(() => SyncEngine.PreviewAsync(config));
            if (items.Count == 0)
            {
                MessageBox.Show(this, L10n.Get("PreviewEmpty"), L10n.Get("PreviewTitle"), MessageBoxButton.OK, MessageBoxImage.Information);
                return false;
            }

            var preview = new SyncPreviewDialog(config, items) { Owner = this };
            if (preview.ShowDialog() != true)
            {
                AppendLog(L10n.Get("LogPreviewCancelled"));
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            AppendLog(string.Format(L10n.Get("LogPreviewFailed"), ex.Message));
            MessageBox.Show(this, ex.Message, L10n.Get("PreviewFailedTitle"), MessageBoxButton.OK, MessageBoxImage.Error);
            return false;
        }
        finally
        {
            _busy = false;
            BtnScan.IsEnabled = true;
            BtnSync.IsEnabled = true;
            BtnSave.IsEnabled = true;
        }
    }

    private async Task ExecuteSyncAsync(SyncConfig config)
    {
        _busy = true;
        BtnScan.IsEnabled = false;
        BtnSync.IsEnabled = false;
        BtnSave.IsEnabled = false;
        AppendLog(string.Empty);
        AppendLog(string.Format(L10n.Get("LogSyncHeader"), config.Name));

        var dialog = new SyncProgressDialog { Owner = this };
        var progress = new Progress<SyncProgress>(dialog.UpdateProgress);
        dialog.Show();

        SyncReport? report = null;
        try
        {
            report = await Task.Run(() => SyncEngine.RunAsync(config, false, AppendLog, progress));
            foreach (var warning in report.Warnings)
            {
                AppendLog(L10n.Get("LogWarningPrefix") + warning);
            }

            foreach (var error in report.Errors)
            {
                AppendLog(L10n.Get("LogErrorPrefix") + error);
            }

            AppendLog(report.Summary);
        }
        catch (Exception ex)
        {
            AppendLog(string.Format(L10n.Get("LogSyncFailed"), ex.Message));
        }
        finally
        {
            dialog.Close();
            _busy = false;
            BtnScan.IsEnabled = true;
            BtnSync.IsEnabled = true;
            BtnSave.IsEnabled = true;
        }

        if (report is { Aborted: true })
        {
            MessageBox.Show(this,
                string.Format(L10n.Get("SyncAbortedMessage"), report.ConflictFiles.Count, Environment.NewLine),
                L10n.Get("ConflictTitle"), MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void AppendLog(string line)
    {
        if (!Dispatcher.CheckAccess())
        {
            Dispatcher.BeginInvoke(new Action(() => AppendLog(line)));
            return;
        }

        _pendingLog.AppendLine(line);
        TxtLog.AppendText(line + Environment.NewLine);
        TxtLog.ScrollToEnd();
    }

    /// <summary>把尚未落盘的日志写入 logs\yymmddHHMMSS.log；没有新日志时不生成文件。</summary>
    private void FlushLog()
    {
        if (_pendingLog.Length == 0)
        {
            return;
        }

        try
        {
            Directory.CreateDirectory(ConfigStore.LogDirectory);
            var path = Path.Combine(ConfigStore.LogDirectory, DateTime.Now.ToString("yyMMddHHmmss") + ".log");
            File.AppendAllText(path, _pendingLog.ToString(), new UTF8Encoding(false));
            _pendingLog.Clear();
        }
        catch (Exception ex)
        {
            // 写日志失败不影响主流程，保留未落盘内容等待下次重试
            TxtLog.AppendText(string.Format(L10n.Get("LogLogSaveFailed"), ex.Message) + Environment.NewLine);
            TxtLog.ScrollToEnd();
        }
    }
}