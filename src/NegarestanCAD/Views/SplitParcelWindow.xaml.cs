using System.Globalization;
using System.Windows;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class SplitParcelWindow : Window
{
    private readonly double _totalArea;

    public double TargetAreaSqMeters { get; private set; }
    public double CutAngleDegrees { get; private set; }

    public SplitParcelWindow(string featureName, double totalAreaSqMeters)
    {
        InitializeComponent();
        _totalArea = totalAreaSqMeters;
        TxtTotalArea.Text = $"محدوده انتخابی: {featureName}  |  مساحت کل: {totalAreaSqMeters:N2} مترمربع";
        TxtTargetArea.Text = (totalAreaSqMeters * 0.5).ToString("F2", CultureInfo.InvariantCulture);
    }

    private void Mode_Changed(object sender, RoutedEventArgs e)
    {
        if (TxtTargetArea == null) return;
        TxtTargetArea.IsEnabled = RbCustomArea.IsChecked == true;
    }

    private void BtnSplit_Click(object sender, RoutedEventArgs e)
    {
        if (RbHalf.IsChecked == true)
        {
            TargetAreaSqMeters = _totalArea * 0.5;
        }
        else
        {
            string norm = PersianTextHelper.ToEnglishDigits(TxtTargetArea.Text.Trim()).Replace("،", ".").Replace(",", ".");
            if (!double.TryParse(norm, NumberStyles.Float, CultureInfo.InvariantCulture, out double val) || val <= 0.5 || val >= _totalArea - 0.5)
            {
                MessageBox.Show($"مساحت باید عددی بین 1 و {_totalArea - 1:N1} مترمربع باشد.", "مقدار نامعتبر", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            TargetAreaSqMeters = val;
        }

        CutAngleDegrees = CmbCutAngle.SelectedIndex switch
        {
            1 => 90.0,
            2 => 45.0,
            3 => 135.0,
            _ => 0.0
        };

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
