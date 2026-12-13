using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace NegarestanCAD.Views;

public partial class AppMessageBoxWindow : Window
{
    public MessageBoxResult Result { get; private set; } = MessageBoxResult.None;
    private readonly MessageBoxButton _buttons;

    public AppMessageBoxWindow(string message, string title, MessageBoxButton buttons, MessageBoxImage icon)
    {
        InitializeComponent();
        _buttons = buttons;
        TxtTitle.Text = string.IsNullOrWhiteSpace(title) ? "نگارستان کد" : title;
        TxtMessage.Text = message ?? string.Empty;

        ApplyIconStyle(icon);
        BuildButtons(buttons);
    }

    private void ApplyIconStyle(MessageBoxImage icon)
    {
        (string glyph, Color badgeBg, Color accent) = icon switch
        {
            MessageBoxImage.Error => ("✕", Color.FromRgb(185, 28, 28), Color.FromRgb(239, 68, 68)),
            MessageBoxImage.Warning => ("!", Color.FromRgb(180, 83, 9), Color.FromRgb(245, 158, 11)),
            MessageBoxImage.Question => ("؟", Color.FromRgb(79, 70, 229), Color.FromRgb(129, 140, 248)),
            MessageBoxImage.Information => ("i", Color.FromRgb(3, 105, 161), Color.FromRgb(56, 189, 248)),
            _ => ("✓", Color.FromRgb(5, 150, 105), Color.FromRgb(52, 211, 153))
        };

        TxtIcon.Text = glyph;
        TxtIcon.FontWeight = FontWeights.Bold;
        TxtIcon.Foreground = Brushes.White;
        IconBadge.Background = new SolidColorBrush(badgeBg);
        HeaderBorder.BorderBrush = new SolidColorBrush(accent);
    }

    private void BuildButtons(MessageBoxButton buttons)
    {
        BtnPanel.Children.Clear();
        switch (buttons)
        {
            case MessageBoxButton.OK:
                AddBtn("تأیید", MessageBoxResult.OK, isPrimary: true);
                break;
            case MessageBoxButton.OKCancel:
                AddBtn("تأیید", MessageBoxResult.OK, isPrimary: true);
                AddBtn("انصراف", MessageBoxResult.Cancel, isPrimary: false);
                break;
            case MessageBoxButton.YesNo:
                AddBtn("بله", MessageBoxResult.Yes, isPrimary: true);
                AddBtn("خیر", MessageBoxResult.No, isPrimary: false);
                break;
            case MessageBoxButton.YesNoCancel:
                AddBtn("بله", MessageBoxResult.Yes, isPrimary: true);
                AddBtn("خیر", MessageBoxResult.No, isPrimary: false);
                AddBtn("انصراف", MessageBoxResult.Cancel, isPrimary: false);
                break;
        }
    }

    private void AddBtn(string label, MessageBoxResult res, bool isPrimary)
    {
        var btn = new Button
        {
            Content = label,
            MinWidth = 86,
            Height = 34,
            Margin = new Thickness(8, 0, 0, 0),
            Padding = new Thickness(16, 4, 16, 4),
            FontSize = 12.5,
            FontWeight = isPrimary ? FontWeights.Bold : FontWeights.Normal,
            Cursor = Cursors.Hand
        };
        if (isPrimary)
        {
            if (TryFindResource("PrimaryButtonStyle") is Style primaryStyle)
                btn.Style = primaryStyle;
        }
        btn.Click += (_, _) =>
        {
            Result = res;
            DialogResult = true;
            Close();
        };
        BtnPanel.Children.Add(btn);
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed)
            DragMove();
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        Result = _buttons == MessageBoxButton.OK ? MessageBoxResult.OK
            : _buttons == MessageBoxButton.YesNo ? MessageBoxResult.No
            : MessageBoxResult.Cancel;
        Close();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            BtnClose_Click(this, new RoutedEventArgs());
            e.Handled = true;
        }
        else if (e.Key == Key.Enter)
        {
            Result = (_buttons == MessageBoxButton.YesNo || _buttons == MessageBoxButton.YesNoCancel)
                ? MessageBoxResult.Yes
                : MessageBoxResult.OK;
            DialogResult = true;
            Close();
            e.Handled = true;
        }
    }
}
