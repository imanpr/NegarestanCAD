using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class AiAssistantWindow : Window
{
    private readonly IReadOnlyList<SurveyFeature> _features;
    private readonly SurveyFeature? _activeFeature;
    private readonly CadRenderModel? _cadModel;
    private readonly AppSettings _settings;

    public bool FeatureUpdated { get; private set; }

    public AiAssistantWindow(
        IReadOnlyList<SurveyFeature> features,
        SurveyFeature? activeFeature,
        CadRenderModel? cadModel,
        AppSettings settings)
    {
        InitializeComponent();
        _features = features;
        _activeFeature = activeFeature;
        _cadModel = cadModel;
        _settings = settings;

        GeminiAiService.Configure(_settings);
        bool isOllama = string.Equals(_settings.AiProvider, "Ollama", StringComparison.OrdinalIgnoreCase);
        TxtApiStatus.Text = (!isOllama && string.IsNullOrWhiteSpace(_settings.VisionApiKey))
            ? "⚠️ کلید API هنوز وارد نشده است — از منوی «تنظیمات» کلید {_settings.AiProvider} خود را وارد کنید."
            : $"✅ متصل به کلید {_settings.AiProvider}  |  محدوده فعال: {(_activeFeature?.DisplayTitleWithDate ?? "هیچ محدوده‌ای انتخاب نشده")}";
    }

    private async void BtnAskCopilot_Click(object sender, RoutedEventArgs e)
    {
        string q = TxtCopilotQuestion.Text.Trim();
        if (string.IsNullOrWhiteSpace(q)) return;

        BtnAskCopilot.IsEnabled = false;
        TxtCopilotOutput.Text = "در حال تحلیل داده‌های پروژه با Gemini...";
        try
        {
            string ctx = GeminiAiService.BuildProjectContextPrompt(_features, _activeFeature);
            string prompt = $"شما دستیار تخصصی سیستم GIS و شهرسازی نگارستان کد هستید. به فارسی دقیق، کوتاه و کاربردی پاسخ دهید.\n\nداده‌های پروژه:\n{ctx}\n\nسؤال کاربر:\n{q}";
            TxtCopilotOutput.Text = await GeminiAiService.GenerateTextAsync(_settings.VisionApiKey, prompt);
        }
        finally
        {
            BtnAskCopilot.IsEnabled = true;
        }
    }

    private async void BtnGenerateReport_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature == null)
        {
            AppDialog.Show(this, "لطفاً ابتدا یک محدوده را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Information);
            return;
        }
        string kind = (CmbReportKind.SelectedItem as ComboBoxItem)?.Content?.ToString() ?? "گزارش کارشناسی";
        BtnGenerateReport.IsEnabled = false;
        TxtGeneratedReport.Text = "در حال نگارش متن رسمی اداری...";
        try
        {
            var analysis = GeometryAnalysisService.AnalyzeParcelContext(_activeFeature, _features, _cadModel);
            string autoDesc = GeometryAnalysisService.BuildAutoParcelDescription(analysis, _settings.UsePersianDigits);
            string prompt = GeminiAiService.BuildOfficialReportPrompt(_activeFeature, kind, autoDesc, _settings.DefaultOrganizationName);
            TxtGeneratedReport.Text = await GeminiAiService.GenerateTextAsync(_settings.VisionApiKey, prompt);
        }
        finally
        {
            BtnGenerateReport.IsEnabled = true;
        }
    }

    private void BtnCopyReport_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(TxtGeneratedReport.Text))
            AppDialog.TryCopyToClipboard(TxtGeneratedReport.Text);
    }

    private void BtnSaveReportToNotes_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature == null || string.IsNullOrWhiteSpace(TxtGeneratedReport.Text)) return;
        _activeFeature.Notes = TxtGeneratedReport.Text.Trim();
        FeatureUpdated = true;
        AppDialog.Show(this, "متن گزارش در توضیحات محدوده فعال ذخیره شد.", "ذخیره شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnPickOldSat_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "تصویر|*.jpg;*.jpeg;*.png;*.webp" };
        if (dlg.ShowDialog(this) == true) TxtOldSatPath.Text = dlg.FileName;
    }

    private void BtnPickNewSat_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "تصویر|*.jpg;*.jpeg;*.png;*.webp" };
        if (dlg.ShowDialog(this) == true) TxtNewSatPath.Text = dlg.FileName;
    }

    private async void BtnCompareSatAi_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtOldSatPath.Text) || string.IsNullOrWhiteSpace(TxtNewSatPath.Text))
        {
            AppDialog.Show(this, "هر دو تصویر قدیم و جدید را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        BtnCompareSatAi.IsEnabled = false;
        TxtSatDiffResult.Text = "در حال مقایسه هوشمند دو تصویر ماهواره‌ای...";
        try
        {
            string prompt = "تصویر اول مربوط به گذشته و تصویر دوم مربوط به وضعیت جدید همان محدوده است. به فارسی رسمی و دقیق گزارش دهید چه تغییراتی (ساخت‌وساز جدید، دیوارکشی، افزایش بنا، تخریب یا تصرف معبر) بین دو تصویر مشاهده می‌شود.";
            TxtSatDiffResult.Text = await GeminiAiService.AnalyzeImagesAsync(_settings.VisionApiKey, prompt, new[] { TxtOldSatPath.Text, TxtNewSatPath.Text });
        }
        finally
        {
            BtnCompareSatAi.IsEnabled = true;
        }
    }

    private void BtnPickFieldPhoto_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "عکس بازدید|*.jpg;*.jpeg;*.png;*.webp" };
        if (dlg.ShowDialog(this) == true) TxtFieldPhotoPath.Text = dlg.FileName;
    }

    private async void BtnAnalyzeFieldPhoto_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(TxtFieldPhotoPath.Text)) return;
        BtnAnalyzeFieldPhoto.IsEnabled = false;
        TxtFieldPhotoResult.Text = "در حال تحلیل عکس بازدید میدانی...";
        try
        {
            string prompt = "این عکس از بازدید میدانی یک ملک شهری گرفته شده است. به فارسی فنی و خلاصه موارد زیر را گزارش دهید: ۱) مرحله پیشرفت فیزیکی ساخت (گودبرداری، فونداسیون، اسکلت، سفت‌کاری، نما، بهره‌برداری) ۲) تعداد طبقات قابل مشاهده ۳) وجود مصالح یا سد معبر احتمالی.";
            TxtFieldPhotoResult.Text = await GeminiAiService.AnalyzeImagesAsync(_settings.VisionApiKey, prompt, new[] { TxtFieldPhotoPath.Text });
        }
        finally
        {
            BtnAnalyzeFieldPhoto.IsEnabled = true;
        }
    }

    private void BtnSaveFieldAnalysisToHistory_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature == null || string.IsNullOrWhiteSpace(TxtFieldPhotoResult.Text)) return;
        _activeFeature.InspectionHistory.Insert(0, new InspectionRecord
        {
            DateShamsi = PersianTextHelper.GetTodayShamsi(false),
            Stage = "تحلیل هوشمند عکس میدانی",
            ViolationSummary = "ثبت‌شده از طریق Gemini Vision",
            PhotoPath = TxtFieldPhotoPath.Text,
            Notes = TxtFieldPhotoResult.Text.Trim()
        });
        FeatureUpdated = true;
        AppDialog.Show(this, "گزارش تحلیل عکس به تاریخچه بازدید ملک اضافه شد.", "ثبت شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
