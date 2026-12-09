using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class CaseManagementWindow : Window
{
    private readonly SurveyFeature _feature;
    private readonly AppSettings _settings;
    private string _pendingPhotoPath = string.Empty;

    public bool Changed { get; private set; }

    public CaseManagementWindow(SurveyFeature feature, AppSettings settings)
    {
        InitializeComponent();
        _feature = feature;
        _settings = settings;

        TxtHeaderParcel.Text = $"پرونده ملک: {_feature.DisplayTitleWithDate}  |  مالک: {_feature.EffectiveOwnerName}  |  مساحت: {_feature.Metrics.GroundAreaSqMeters:N2} م²";
        TxtVisitDate.Text = PersianTextHelper.GetTodayShamsi(false);
        LstInspections.ItemsSource = null;
        LstInspections.ItemsSource = _feature.InspectionHistory;

        var f = _settings.MunicipalFees ?? new MunicipalFeeSettings();
        TxtFeeP.Text = f.RegionalValueP.ToString("0", CultureInfo.InvariantCulture);
        TxtPermitMult.Text = f.PermitMultiplier.ToString("0.##", CultureInfo.InvariantCulture);
        TxtViolationMult.Text = f.ViolationMultiplier.ToString("0.##", CultureInfo.InvariantCulture);
        TxtPermitArea.Text = (_feature.Metrics.GroundAreaSqMeters * 0.6).ToString("0.##", CultureInfo.InvariantCulture);

        RecalcFees();
    }

    private void BtnAttachVisitPhoto_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "تصویر بازدید|*.jpg;*.jpeg;*.png;*.webp" };
        if (dlg.ShowDialog(this) == true)
            _pendingPhotoPath = dlg.FileName;
    }

    private void BtnAddVisit_Click(object sender, RoutedEventArgs e)
    {
        string stage = (CmbVisitStage.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "بازدید";
        _feature.InspectionHistory.Insert(0, new InspectionRecord
        {
            DateShamsi = string.IsNullOrWhiteSpace(TxtVisitDate.Text) ? PersianTextHelper.GetTodayShamsi(false) : TxtVisitDate.Text.Trim(),
            Stage = stage,
            ViolationSummary = TxtVisitViolation.Text.Trim(),
            PhotoPath = _pendingPhotoPath,
            Notes = TxtVisitNotes.Text.Trim()
        });
        _pendingPhotoPath = string.Empty;
        TxtVisitViolation.Clear();
        TxtVisitNotes.Clear();
        LstInspections.ItemsSource = null;
        LstInspections.ItemsSource = _feature.InspectionHistory;
        Changed = true;
    }

    private void BtnDeleteVisit_Click(object sender, RoutedEventArgs e)
    {
        if (LstInspections.SelectedItem is InspectionRecord rec)
        {
            _feature.InspectionHistory.Remove(rec);
            LstInspections.ItemsSource = null;
            LstInspections.ItemsSource = _feature.InspectionHistory;
            Changed = true;
        }
    }

    private void FeeInput_Changed(object sender, TextChangedEventArgs e)
    {
        if (IsLoaded) RecalcFees();
    }

    private void RecalcFees()
    {
        if (TxtFeeSummary == null) return;
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtFeeP.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double p);
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtPermitArea.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double permitArea);
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtViolationArea.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double violArea);
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtPermitMult.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double permitMult);
        double.TryParse(PersianTextHelper.ToEnglishDigits(TxtViolationMult.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double violMult);

        double permitFee = Math.Max(0, permitArea * p * permitMult);
        double violFee = Math.Max(0, violArea * p * violMult);
        double total = permitFee + violFee;

        TxtFeeSummary.Text =
            $"• برآورد عوارض پروانه ساختمانی: {permitFee:N0} ریال ({permitFee / 10:N0} تومان)\n" +
            $"• برآورد جریمه / مازاد تراکم: {violFee:N0} ریال ({violFee / 10:N0} تومان)\n" +
            $"• جمع کل برآورد اولیه: {total:N0} ریال ({total / 10:N0} تومان)";
    }

    private void BtnSaveFeeDefaults_Click(object sender, RoutedEventArgs e)
    {
        _settings.MunicipalFees ??= new MunicipalFeeSettings();
        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtFeeP.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double p))
            _settings.MunicipalFees.RegionalValueP = p;
        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtPermitMult.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double pm))
            _settings.MunicipalFees.PermitMultiplier = pm;
        if (double.TryParse(PersianTextHelper.ToEnglishDigits(TxtViolationMult.Text), NumberStyles.Any, CultureInfo.InvariantCulture, out double vm))
            _settings.MunicipalFees.ViolationMultiplier = vm;
        SettingsService.Save(_settings);
        MessageBox.Show(this, "ضرایب پیش‌فرض عوارض ذخیره شد.", "ذخیره شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnAppendFeeToNotes_Click(object sender, RoutedEventArgs e)
    {
        string line = TxtFeeSummary.Text.Replace("\n", " | ");
        _feature.Notes = string.IsNullOrWhiteSpace(_feature.Notes) ? line : _feature.Notes.Trim() + Environment.NewLine + line;
        Changed = true;
        MessageBox.Show(this, "برآورد عوارض به توضیحات ملک اضافه شد.", "انجام شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
