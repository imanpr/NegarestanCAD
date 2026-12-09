using System.IO;
using System.Windows;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class ArchiveToolsWindow : Window
{
    private readonly ProjectDocument _currentDoc;
    private readonly IReadOnlyList<SurveyFeature> _features;
    private readonly SurveyFeature? _activeFeature;
    private readonly PrintSettings _printSettings;
    private readonly bool _useGround;
    private readonly bool _persianDigits;

    public string? ProjectPathToOpen { get; private set; }

    public ArchiveToolsWindow(
        ProjectDocument currentDoc,
        IReadOnlyList<SurveyFeature> features,
        SurveyFeature? activeFeature,
        PrintSettings printSettings,
        bool useGround,
        bool persianDigits)
    {
        InitializeComponent();
        _currentDoc = currentDoc;
        _features = features;
        _activeFeature = activeFeature;
        _printSettings = printSettings;
        _useGround = useGround;
        _persianDigits = persianDigits;

        TxtArchiveDir.Text = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
    }

    private void BtnPickArchiveDir_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "انتخاب پوشه بایگانی پروژه‌های نگارستان کَد" };
        if (dlg.ShowDialog(this) == true)
            TxtArchiveDir.Text = dlg.FolderName;
    }

    private void BtnRunArchiveSearch_Click(object sender, RoutedEventArgs e)
    {
        var hits = ArchiveAndExportService.SearchArchiveFolder(TxtArchiveDir.Text, TxtArchiveQuery.Text);
        LstArchiveResults.ItemsSource = hits;
        TxtArchiveStatus.Text = $"تعداد {hits.Count} مورد در فایل‌های بایگانی یافت شد.";
    }

    private void LstArchiveResults_MouseDoubleClick(object sender, System.Windows.Input.MouseButtonEventArgs e)
        => BtnOpenSelectedArchive_Click(sender, e);

    private void BtnOpenSelectedArchive_Click(object sender, RoutedEventArgs e)
    {
        if (LstArchiveResults.SelectedItem is ArchiveSearchHit hit && File.Exists(hit.ProjectFilePath))
        {
            ProjectPathToOpen = hit.ProjectFilePath;
            DialogResult = true;
        }
    }

    private void BtnCompareProject_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "پروژه نگارستان کَد (*.cadproj)|*.cadproj" };
        if (dlg.ShowDialog(this) != true) return;

        var baseline = ProjectIoService.LoadProject(dlg.FileName);
        if (baseline == null)
        {
            MessageBox.Show(this, "فایل پروژه مبنا قابل خواندن نیست.", "خطا", MessageBoxButton.OK, MessageBoxImage.Error);
            return;
        }
        var diffs = ArchiveAndExportService.CompareProjects(_features, baseline);
        LstDiffResults.ItemsSource = diffs;
        TxtDiffSummary.Text = diffs.Count == 0 ? "هیچ تفاوتی میان دو نسخه وجود ندارد." : $"تعداد {diffs.Count} تغییر شناسایی شد.";
    }

    private void BtnExportHtmlMap_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "Interactive HTML Map (*.html)|*.html", FileName = "NegarestanCAD_Map.html" };
        if (dlg.ShowDialog(this) != true) return;
        HtmlMapExportService.ExportInteractiveHtmlMap(dlg.FileName, _currentDoc.ProjectName, _features, _useGround, _persianDigits);
        MessageBox.Show(this, "فایل نقشه تعاملی HTML با موفقیت ساخته شد و آماده ارسال در واتساپ/ایتا است.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnExportExecExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "Excel Workbook (*.xlsx)|*.xlsx", FileName = "گزارش_مدیریتی_املاک.xlsx" };
        if (dlg.ShowDialog(this) != true) return;
        ArchiveAndExportService.ExportExecutiveExcel(dlg.FileName, _features, _useGround);
        MessageBox.Show(this, "گزارش اکسل مدیریتی ۳ شیتی با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnCreatePack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "بسته قابل انتقال نگارستان (*.ngpack)|*.ngpack", FileName = "NegarestanProject.ngpack" };
        if (dlg.ShowDialog(this) != true) return;
        ArchiveAndExportService.CreatePortablePack(dlg.FileName, _currentDoc, _printSettings);
        MessageBox.Show(this, "بسته قابل انتقال پروژه (.ngpack) با تمام ضمائم ساخته شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnExtractPack_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "بسته قابل انتقال نگارستان (*.ngpack)|*.ngpack" };
        if (dlg.ShowDialog(this) != true) return;
        string extractDir = Path.Combine(Path.GetDirectoryName(dlg.FileName) ?? Path.GetTempPath(), Path.GetFileNameWithoutExtension(dlg.FileName) + "_Unpacked");
        string? projPath = ArchiveAndExportService.ExtractPortablePack(dlg.FileName, extractDir);
        if (!string.IsNullOrWhiteSpace(projPath))
        {
            ProjectPathToOpen = projPath;
            DialogResult = true;
        }
    }

    private void BtnExportStakeoutCsv_Click(object sender, RoutedEventArgs e) => ExportStakeout(leicaGsi: false);
    private void BtnExportStakeoutGsi_Click(object sender, RoutedEventArgs e) => ExportStakeout(leicaGsi: true);

    private void ExportStakeout(bool leicaGsi)
    {
        if (_activeFeature == null || _activeFeature.Points.Count == 0)
        {
            MessageBox.Show(this, "ابتدا یک محدوده دارای نقطه را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new SaveFileDialog
        {
            Filter = leicaGsi ? "Leica GSI (*.gsi)|*.gsi" : "Stakeout CSV (*.csv)|*.csv",
            FileName = $"Stakeout_{_activeFeature.Name}.{(leicaGsi ? "gsi" : "csv")}"
        };
        if (dlg.ShowDialog(this) != true) return;
        ArchiveAndExportService.ExportStakeoutFile(dlg.FileName, _activeFeature, leicaGsi);
        MessageBox.Show(this, "فایل پیاده‌سازی نقشه (Stakeout) با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }
}
