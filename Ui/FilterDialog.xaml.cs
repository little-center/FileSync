using System.Collections.ObjectModel;
using System.Windows;

namespace FileSync.Ui;

public partial class FilterDialog : Window
{
    private readonly ObservableCollection<string> _patterns;

    public FilterDialog(IEnumerable<string> patterns)
    {
        InitializeComponent();
        FlowDirection = L10n.LayoutDirection;
        _patterns = new ObservableCollection<string>(patterns.Where(p => !string.IsNullOrWhiteSpace(p)));
        LstPatterns.ItemsSource = _patterns;
    }

    public IReadOnlyList<string> Patterns => _patterns.ToList();

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        var pattern = TxtNewPattern.Text.Trim();
        if (pattern.Length == 0)
        {
            return;
        }

        if (!_patterns.Contains(pattern))
        {
            _patterns.Add(pattern);
        }

        TxtNewPattern.Clear();
        TxtNewPattern.Focus();
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (LstPatterns.SelectedItem is string selected)
        {
            _patterns.Remove(selected);
        }
    }

    private void Ok_Click(object sender, RoutedEventArgs e) => DialogResult = true;
}