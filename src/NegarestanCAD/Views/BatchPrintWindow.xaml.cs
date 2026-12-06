using System.IO;
using System.Windows;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class BatchPrintWindow : Window
{
    public sealed class BatchRowItem
    {
        public SurveyFeature Feature { get; init; } = null!;
        public bool IsSelected { get; set; }
        public string DisplayText => $"{Feature.EffectiveOwnerName}" +
            (string.IsNullOrWhiteSpace(Feature.ParcelNumber) ? "" : $" | پلاک {Feature.ParcelNumber}") +
            (string.IsNullOrWhiteSpace(Feature.GroupName) ? "" : $" | {Feature.GroupName}") +
            $" ({Feature.Points.Count} نقطه)";
    }

    private readonly CadRenderModel? _cadModel;
    private readonly PrintSettings _baseSettings;
    private readonly bool _persianDigits;
    private readonly int _zone;
    private readonly bool _northern;
    private readonly double _fallbackLat, _fallbackLon;
    private readonly IReadOnlyList<CadDimensionItem> _dimensions;
    private readonly IReadOnlyList<MapAnnotationPin> _pins;
    private readonly List<BatchRowItem> _rows;

    public BatchPrintWindow(
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature> allFeatures,
        PrintSettings baseSettings,
        bool persianDigits,
        int activeZone,
        bool activeNorthern,
        double fallbackLat,
        double fallbackLon,
        IReadOnlyList<CadDimensionItem> dimensions,
        IReadOnlyList<MapAnnotationPin> pins)
    {
        InitializeComponent();
        FontFamily = App.PersianFontFamily;
        _cadModel = cadModel;
        _baseSettings = baseSettings;
        _persianDigits = persianDigits;
        _zone = activeZone;
        _northern = activeNorthern;
        _fallbackLat = fallbackLat;
        _fallbackLon = fallbackLon;
        _dimensions = dimensions;
        _pins = pins;

        _rows = allFeatures.Where(f => f.Points.Count > 0)
            .Select(f => new BatchRowItem { Feature = f, IsSelected = f.IsVisible })
            .ToList();
        LstBatchFeatures.ItemsSource = _rows;
        ChkBatchQr.IsChecked = baseSettings.ShowQrCode;
        ChkBatchGeoJsonQr.IsChecked = baseSettings.ShowGeoJsonQrCode;
        ChkBatchAttachments.IsChecked = baseSettings.ShowAttachmentsPage;
        UpdateCount();
    }

    private void UpdateCount()
    {
        int sel = _rows.Count(r => r.IsSelected);
        TxtSelectedCount.Text = $"انتخاب‌شده: {sel} از {_rows.Count} قطعه";
    }

    private void ItemCheck_Changed(object sender, RoutedEventArgs e) => UpdateCount();

    private void BtnSelectAll_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsSelected = true;
        LstBatchFeatures.Items.Refresh();
        UpdateCount();
    }

    private void BtnSelectVisible_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsSelected = r.Feature.IsVisible;
        LstBatchFeatures.Items.Refresh();
        UpdateCount();
    }

    private void BtnSelectNone_Click(object sender, RoutedEventArgs e)
    {
        foreach (var r in _rows) r.IsSelected = false;
        LstBatchFeatures.Items.Refresh();
        UpdateCount();
    }

    private void BtnRunBatchPrint_Click(object sender, RoutedEventArgs e)
    {
        var selected = _rows.Where(r => r.IsSelected).Select(r => r.Feature).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("حداقل یک ملک را برای چاپ گروهی انتخاب کنید.", "انتخاب نشده", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        _baseSettings.ShowQrCode = ChkBatchQr.IsChecked == true;
        _baseSettings.ShowGeoJsonQrCode = ChkBatchGeoJsonQr.IsChecked == true;
        _baseSettings.ShowAttachmentsPage = ChkBatchAttachments.IsChecked == true;

        try
        {
            bool ok = OfficialPrintService.PrintBatchFixedDocument(
                _cadModel, selected, _baseSettings, _persianDigits,
                _zone, _northern, _fallbackLat, _fallbackLon, _dimensions, _pins);
            if (ok)
                MessageBox.Show($"سند رسمی {selected.Count} ملک با موفقیت به چاپگر/PDF ارسال شد.", "چاپ گروهی", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در چاپ گروهی:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void BtnRunBatchPng_Click(object sender, RoutedEventArgs e)
    {
        var selected = _rows.Where(r => r.IsSelected).Select(r => r.Feature).ToList();
        if (selected.Count == 0)
        {
            MessageBox.Show("حداقل یک ملک را انتخاب کنید.", "انتخاب نشده", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new OpenFolderDialog { Title = "انتخاب پوشه ذخیره برگه‌های PNG (300 DPI)" };
        if (dlg.ShowDialog() != true) return;

        _baseSettings.ShowQrCode = ChkBatchQr.IsChecked == true;
        _baseSettings.ShowGeoJsonQrCode = ChkBatchGeoJsonQr.IsChecked == true;
        _baseSettings.ShowAttachmentsPage = ChkBatchAttachments.IsChecked == true;

        try
        {
            int count = OfficialPrintService.ExportBatchToPngFolder(
                dlg.FolderName, _cadModel, selected, _baseSettings, _persianDigits,
                _zone, _northern, _fallbackLat, _fallbackLon, _dimensions, _pins);
            MessageBox.Show($"تعداد {count} برگه رسمی با کیفیت 300 DPI در پوشه زیر ذخیره شد:\n{dlg.FolderName}", "خروجی گروهی PNG", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        catch (Exception ex)
        {
            MessageBox.Show($"خطا در خروجی گروهی PNG:\n{ex.Message}", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }
}
