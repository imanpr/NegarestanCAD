using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using NegarestanCAD.Models;

namespace NegarestanCAD.Views;

public partial class FeatureDetailsWindow : Window
{
    private readonly SurveyFeature _feature;
    private string _selectedColorHex;

    public FeatureDetailsWindow(SurveyFeature feature)
    {
        InitializeComponent();
        _feature = feature;
        _selectedColorHex = feature.ColorHex;

        TxtFeatureName.Text = feature.Name;
        TxtOwnerName.Text = string.IsNullOrWhiteSpace(feature.OwnerName) ? feature.Name : feature.OwnerName;
        TxtPhone.Text = feature.PhoneNumber;
        TxtParcel.Text = feature.ParcelNumber;
        CmbLandUse.Text = feature.LandUse;
        TxtAddress.Text = feature.Address;
        TxtNotes.Text = feature.Notes;

        BuildColorSwatches();
    }

    private void BuildColorSwatches()
    {
        ColorSwatchesPanel.Children.Clear();
        foreach (string hex in SurveyFeature.DefaultColorPalette)
        {
            bool isSelected = hex.Equals(_selectedColorHex, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Width = 30,
                Height = 26,
                Margin = new Thickness(0, 0, 6, 6),
                Padding = new Thickness(0),
                Background = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)),
                BorderBrush = isSelected ? Brushes.White : new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                BorderThickness = new Thickness(isSelected ? 2.5 : 1.0),
                Tag = hex
            };
            btn.Click += (s, _) =>
            {
                if (s is Button b && b.Tag is string h)
                {
                    _selectedColorHex = h;
                    BuildColorSwatches();
                }
            };
            ColorSwatchesPanel.Children.Add(btn);
        }
    }

    private void BtnSave_Click(object sender, RoutedEventArgs e)
    {
        string name = TxtFeatureName.Text.Trim();
        if (string.IsNullOrWhiteSpace(name))
        {
            MessageBox.Show("نام محدوده نمی‌تواند خالی باشد.", "ورودی الزامی", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _feature.Name = name;
        _feature.OwnerName = string.IsNullOrWhiteSpace(TxtOwnerName.Text) ? name : TxtOwnerName.Text.Trim();
        _feature.PhoneNumber = TxtPhone.Text.Trim();
        _feature.ParcelNumber = TxtParcel.Text.Trim();
        _feature.LandUse = CmbLandUse.Text.Trim();
        _feature.Address = TxtAddress.Text.Trim();
        _feature.Notes = TxtNotes.Text.Trim();
        _feature.ColorHex = _selectedColorHex;

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
