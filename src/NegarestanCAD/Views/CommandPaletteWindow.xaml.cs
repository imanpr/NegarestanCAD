using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace NegarestanCAD.Views;

public class CommandPaletteEntry
{
    public string Title { get; set; } = string.Empty;
    public string Category { get; set; } = string.Empty;
    public string Keywords { get; set; } = string.Empty;
    public Action Execute { get; set; } = () => { };
}

public partial class CommandPaletteWindow : Window
{
    private readonly List<CommandPaletteEntry> _allEntries;

    public CommandPaletteWindow(List<CommandPaletteEntry> entries)
    {
        InitializeComponent();
        _allEntries = entries;
        LstItems.ItemsSource = _allEntries;
        if (_allEntries.Count > 0) LstItems.SelectedIndex = 0;
        Loaded += (_, _) => TxtSearch.Focus();
    }

    private void TxtSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        string q = TxtSearch.Text.Trim();
        var filtered = string.IsNullOrWhiteSpace(q)
            ? _allEntries
            : _allEntries.Where(x =>
                x.Title.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Category.Contains(q, StringComparison.OrdinalIgnoreCase) ||
                x.Keywords.Contains(q, StringComparison.OrdinalIgnoreCase)).ToList();

        LstItems.ItemsSource = filtered;
        if (filtered.Count > 0) LstItems.SelectedIndex = 0;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close();
            e.Handled = true;
        }
        else if (e.Key == Key.Down && LstItems.Items.Count > 0)
        {
            LstItems.SelectedIndex = Math.Min(LstItems.Items.Count - 1, LstItems.SelectedIndex + 1);
            LstItems.ScrollIntoView(LstItems.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Up && LstItems.Items.Count > 0)
        {
            LstItems.SelectedIndex = Math.Max(0, LstItems.SelectedIndex - 1);
            LstItems.ScrollIntoView(LstItems.SelectedItem);
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            RunSelected();
            e.Handled = true;
        }
    }

    private void LstItems_MouseDoubleClick(object sender, MouseButtonEventArgs e) => RunSelected();

    private void RunSelected()
    {
        if (LstItems.SelectedItem is CommandPaletteEntry entry)
        {
            Close();
            entry.Execute();
        }
    }
}
