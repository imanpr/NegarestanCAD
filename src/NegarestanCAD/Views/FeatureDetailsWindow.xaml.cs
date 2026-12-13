using NegarestanCAD.Services;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using NegarestanCAD.Models;

namespace NegarestanCAD.Views;

public partial class FeatureDetailsWindow : Window
{
    private readonly SurveyFeature _feature;
    private readonly List<ParcelAttachment> _attachments;
    private string _selectedColorHex;

    public FeatureDetailsWindow(SurveyFeature feature)
    {
        InitializeComponent();
        FontFamily = App.PersianFontFamily;
        _feature = feature;
        _selectedColorHex = feature.ColorHex;
        _attachments = feature.Attachments
            .Select(a => new ParcelAttachment { Id = a.Id, FilePath = a.FilePath, Caption = a.Caption, AddedAtUtc = a.AddedAtUtc })
            .ToList();

        TxtFeatureName.Text = feature.Name;
        TxtOwnerName.Text = feature.OwnerName;
        TxtPhone.Text = feature.PhoneNumber;
        TxtParcel.Text = feature.ParcelNumber;
        TxtGroupName.Text = feature.GroupName;

        foreach (var st in SurveyFeature.StandardCaseStatuses)
            CmbCaseStatus.Items.Add(st);
        CmbCaseStatus.Text = string.IsNullOrWhiteSpace(feature.CaseStatus) ? "نامشخص" : feature.CaseStatus;

        CmbLandUse.Text = feature.LandUse;
        TxtAddress.Text = feature.Address;
        TxtNotes.Text = feature.Notes;

        RefreshAttachmentList();
        BuildColorSwatches();
    }

    private void RefreshAttachmentList()
    {
        LstAttachments.Items.Clear();
        foreach (var att in _attachments)
        {
            string fn = Path.GetFileName(att.FilePath);
            string label = string.IsNullOrWhiteSpace(att.Caption) ? fn : $"{att.Caption} ({fn})";
            LstAttachments.Items.Add(new ListBoxItem { Content = $"📷 {label}", Tag = att.Id });
        }
    }

    private void BtnAddAttachment_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog
        {
            Title = "انتخاب تصویر بازدید میدانی یا اسکن مدرک",
            Filter = "تصاویر و PDF (*.jpg;*.jpeg;*.png;*.bmp;*.pdf)|*.jpg;*.jpeg;*.png;*.bmp;*.pdf|همه فایل‌ها (*.*)|*.*",
            Multiselect = true
        };
        if (dlg.ShowDialog() != true) return;
        foreach (var fp in dlg.FileNames)
        {
            _attachments.Add(new ParcelAttachment
            {
                FilePath = fp,
                Caption = Path.GetFileNameWithoutExtension(fp)
            });
        }
        RefreshAttachmentList();
    }

    private void BtnOpenAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (LstAttachments.SelectedItem is not ListBoxItem lbi || lbi.Tag is not string id) return;
        var att = _attachments.FirstOrDefault(a => a.Id == id);
        if (att == null || !File.Exists(att.FilePath))
        {
            AppDialog.Show("فایل پیوست در مسیر ثبت‌شده یافت نشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        try { Process.Start(new ProcessStartInfo(att.FilePath) { UseShellExecute = true }); }
        catch { }
    }

    private void BtnRemoveAttachment_Click(object sender, RoutedEventArgs e)
    {
        if (LstAttachments.SelectedItem is not ListBoxItem lbi || lbi.Tag is not string id) return;
        _attachments.RemoveAll(a => a.Id == id);
        RefreshAttachmentList();
    }

    private void BuildColorSwatches()
    {
        ColorSwatchesPanel.Children.Clear();
        foreach (var hex in SurveyFeature.DefaultColorPalette)
        {
            Color c = (Color)ColorConverter.ConvertFromString(hex);
            bool isSelected = hex.Equals(_selectedColorHex, StringComparison.OrdinalIgnoreCase);
            var btn = new Button
            {
                Width = 30, Height = 26, Margin = new Thickness(0, 0, 6, 6),
                Background = new SolidColorBrush(c),
                BorderBrush = isSelected ? Brushes.White : new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = isSelected ? new Thickness(2.5) : new Thickness(1),
                ToolTip = hex,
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
            AppDialog.Show("نام محدوده نمی‌تواند خالی باشد.", "خطا", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        _feature.Name = name;
        _feature.OwnerName = TxtOwnerName.Text.Trim();
        _feature.PhoneNumber = TxtPhone.Text.Trim();
        _feature.ParcelNumber = TxtParcel.Text.Trim();
        _feature.GroupName = TxtGroupName.Text.Trim();
        _feature.CaseStatus = string.IsNullOrWhiteSpace(CmbCaseStatus.Text) ? "نامشخص" : CmbCaseStatus.Text.Trim();
        _feature.LandUse = CmbLandUse.Text.Trim();
        _feature.Address = TxtAddress.Text.Trim();
        _feature.Notes = TxtNotes.Text.Trim();
        _feature.ColorHex = _selectedColorHex;
        _feature.Attachments = _attachments;

        DialogResult = true;
        Close();
    }

    private void BtnCancel_Click(object sender, RoutedEventArgs e)
    {
        DialogResult = false;
        Close();
    }
}
