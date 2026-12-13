using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using NegarestanCAD.Models;

namespace NegarestanCAD.Views;

public partial class FeatureBrowserWindow : Window
{
    private readonly Func<IReadOnlyList<SurveyFeature>> _getFeatures;
    private readonly Action<string, bool> _onSelectFeature;
    private readonly Action _onVisibilityChanged;
    private bool _suppressFilter;

    public FeatureBrowserWindow(
        Func<IReadOnlyList<SurveyFeature>> getFeatures,
        Action<string, bool> onSelectFeature,
        Action onVisibilityChanged)
    {
        InitializeComponent();
        _getFeatures = getFeatures;
        _onSelectFeature = onSelectFeature;
        _onVisibilityChanged = onVisibilityChanged;
        ReloadData();
    }

    public void ReloadData()
    {
        _suppressFilter = true;
        var all = _getFeatures();

        void FillCombo(ComboBox cb, IEnumerable<string> values)
        {
            string? prev = cb.SelectedItem as string;
            cb.Items.Clear();
            cb.Items.Add("همه");
            foreach (var v in values.Where(s => !string.IsNullOrWhiteSpace(s)).Distinct().OrderBy(s => s))
                cb.Items.Add(v);
            cb.SelectedItem = prev != null && cb.Items.Contains(prev) ? prev : "همه";
        }

        FillCombo(CmbLandUse, all.Select(f => f.LandUse));
        FillCombo(CmbGroup, all.Select(f => f.GroupName));
        FillCombo(CmbStatus, all.Select(f => f.CaseStatus));
        _suppressFilter = false;
        ApplyFilters();
    }

    private void ApplyFilters()
    {
        var all = _getFeatures();
        string q = (TxtSearch.Text ?? string.Empty).Trim();
        string dFrom = (TxtDateFrom.Text ?? string.Empty).Trim();
        string dTo = (TxtDateTo.Text ?? string.Empty).Trim();
        string lu = CmbLandUse.SelectedItem as string ?? "همه";
        string grp = CmbGroup.SelectedItem as string ?? "همه";
        string st = CmbStatus.SelectedItem as string ?? "همه";

        IEnumerable<SurveyFeature> filtered = all;
        if (!string.IsNullOrWhiteSpace(q))
        {
            filtered = filtered.Where(f =>
                (f.Name?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                (f.OwnerName?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                (f.ParcelNumber?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                (f.Notes?.Contains(q, StringComparison.OrdinalIgnoreCase) == true) ||
                (f.CreatedAtShamsi?.Contains(q, StringComparison.OrdinalIgnoreCase) == true));
        }
        if (!string.IsNullOrWhiteSpace(dFrom))
            filtered = filtered.Where(f => string.CompareOrdinal(f.CreatedAtShamsi ?? "", dFrom) >= 0);
        if (!string.IsNullOrWhiteSpace(dTo))
            filtered = filtered.Where(f => string.CompareOrdinal(f.CreatedAtShamsi ?? "", dTo) <= 0);
        if (lu != "همه") filtered = filtered.Where(f => string.Equals(f.LandUse, lu, StringComparison.OrdinalIgnoreCase));
        if (grp != "همه") filtered = filtered.Where(f => string.Equals(f.GroupName, grp, StringComparison.OrdinalIgnoreCase));
        if (st != "همه") filtered = filtered.Where(f => string.Equals(f.CaseStatus, st, StringComparison.OrdinalIgnoreCase));

        var list = filtered.OrderByDescending(f => f.CreatedAtShamsi).ToList();
        DgFeatures.ItemsSource = list;
        double totalArea = list.Sum(f => f.Metrics.GroundAreaSqMeters);
        TxtFooterSummary.Text = $"نمایش {list.Count} از {all.Count} محدوده   |   مجموع مساحت فیلترشده: {totalArea:N2} مترمربع";
    }

    private void FilterChanged(object sender, EventArgs e)
    {
        if (!IsLoaded || _suppressFilter) return;
        ApplyFilters();
    }

    private void BtnClearFilters_Click(object sender, RoutedEventArgs e)
    {
        _suppressFilter = true;
        TxtSearch.Text = string.Empty;
        TxtDateFrom.Text = string.Empty;
        TxtDateTo.Text = string.Empty;
        CmbLandUse.SelectedIndex = 0;
        CmbGroup.SelectedIndex = 0;
        CmbStatus.SelectedIndex = 0;
        _suppressFilter = false;
        ApplyFilters();
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => ReloadData();

    private void DgFeatures_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (DgFeatures.SelectedItem is SurveyFeature f)
            _onSelectFeature(f.Id, false);
    }

    private void DgFeatures_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (DgFeatures.SelectedItem is SurveyFeature f)
            _onSelectFeature(f.Id, true);
    }

    private void BtnSelectAndZoom_Click(object sender, RoutedEventArgs e)
    {
        if (DgFeatures.SelectedItem is SurveyFeature f)
            _onSelectFeature(f.Id, true);
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e)
    {
        _onVisibilityChanged();
        Close();
    }
}
