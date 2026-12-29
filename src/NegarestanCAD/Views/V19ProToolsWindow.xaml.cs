using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using NegarestanCAD.Models;
using NegarestanCAD.Services;

namespace NegarestanCAD.Views;

public partial class V19ProToolsWindow : Window
{
    private readonly SurveyFeature _activeFeature;
    private readonly IReadOnlyList<SurveyFeature> _allFeatures;
    private readonly PrintSettings _printSettings;
    private readonly bool _useGroundArea;
    private readonly bool _persianDigits;
    private readonly int _utmZone;
    private readonly bool _isNorthern;
    private readonly Action<List<SurveyPoint>?, string>? _onVisualDiffRequested;

    private string _lastTourUrl = string.Empty;
    private readonly IReadOnlyList<(string Title, string Body)> _snippets;

    public List<SurveyPoint>? UpdatedActivePoints { get; private set; }
    public List<SurveyFeature> AddedFeatures { get; } = new();
    public bool ActiveNotesUpdated { get; private set; }
    public string? ProjectPathToOpen { get; private set; }

    public V19ProToolsWindow(
        SurveyFeature activeFeature,
        IReadOnlyList<SurveyFeature> allFeatures,
        PrintSettings printSettings,
        bool useGroundArea,
        bool persianDigits,
        int utmZone,
        bool isNorthern,
        int initialTabIndex = 0,
        Action<List<SurveyPoint>?, string>? onVisualDiffRequested = null)
    {
        InitializeComponent();
        _activeFeature = activeFeature;
        _allFeatures = allFeatures;
        _printSettings = printSettings;
        _useGroundArea = useGroundArea;
        _persianDigits = persianDigits;
        _utmZone = utmZone;
        _isNorthern = isNorthern;
        _onVisualDiffRequested = onVisualDiffRequested;
        _snippets = V19ProToolsService.GetDefaultAdminSnippets();

        if (initialTabIndex >= 0 && initialTabIndex < MainTabs.Items.Count)
            MainTabs.SelectedIndex = initialTabIndex;

        PopulateInitialData();
    }

    private void PopulateInitialData()
    {
        double area = _useGroundArea ? _activeFeature.Metrics.GroundAreaSqMeters : _activeFeature.Metrics.PlanarAreaSqMeters;
        TxtActiveParcelHeader.Text = $"ملک فعال: {_activeFeature.EffectiveOwnerName} ({area:N2} m² | {_activeFeature.Points.Count} نقطه)";
        TxtArt101Area.Text = area > 0 ? $"{area:0.##}" : "1000";

        CmbChamferVertex.Items.Clear();
        for (int i = 0; i < _activeFeature.Points.Count; i++)
            CmbChamferVertex.Items.Add(new ComboBoxItem { Content = $"گوشه {_activeFeature.Points[i].Label} (نقطه {i + 1})", Tag = i });
        if (CmbChamferVertex.Items.Count > 0) CmbChamferVertex.SelectedIndex = 0;

        CmbSetbackRef.Items.Clear();
        foreach (var f in _allFeatures)
        {
            if (f.Id == _activeFeature.Id || f.Points.Count == 0) continue;
            CmbSetbackRef.Items.Add(new ComboBoxItem { Content = $"{f.Name} ({f.Points.Count} نقطه)", Tag = f });
        }
        if (CmbSetbackRef.Items.Count > 0) CmbSetbackRef.SelectedIndex = 0;

        LstSnippets.Items.Clear();
        foreach (var s in _snippets)
            LstSnippets.Items.Add(new ListBoxItem { Content = $"{s.Title}\n   {s.Body}", Tag = s.Body });

        CmbHistorySnapshot.Items.Clear();
        foreach (var v in _activeFeature.VersionHistory)
            CmbHistorySnapshot.Items.Add(new ComboBoxItem { Content = $"{v.TimestampShamsi} — {v.Label} ({v.AreaSqMeters:N2} m²)", Tag = v });
        if (CmbHistorySnapshot.Items.Count > 0) CmbHistorySnapshot.SelectedIndex = 0;

        CmbBeforeFeature.Items.Clear();
        CmbAfterFeature.Items.Clear();
        foreach (var f in _allFeatures)
        {
            if (f.Points.Count < 2) continue;
            string lbl = $"{f.Name} ({f.Metrics.GroundAreaSqMeters:N1} m²)";
            CmbBeforeFeature.Items.Add(new ComboBoxItem { Content = lbl, Tag = f });
            CmbAfterFeature.Items.Add(new ComboBoxItem { Content = lbl, Tag = f });
        }
        if (CmbBeforeFeature.Items.Count > 0) CmbBeforeFeature.SelectedIndex = 0;
        if (CmbAfterFeature.Items.Count > 1) CmbAfterFeature.SelectedIndex = 1;
        else if (CmbAfterFeature.Items.Count == 1) CmbAfterFeature.SelectedIndex = 0;
    }

    private void BtnApplyChamfer_Click(object sender, RoutedEventArgs e)
    {
        if (CmbChamferVertex.SelectedItem is not ComboBoxItem cbi || cbi.Tag is not int idx) return;
        if (!PersianTextHelper.TryParseFlexibleDouble(TxtChamferLength.Text, out double len) || len <= 0.05)
        {
            AppDialog.Show("طول پخ معتبر نیست.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var res = V19ProToolsService.ApplyCornerChamfer(_activeFeature, idx, len);
        TxtChamferResult.Text = res.Summary;
        if (res.Points.Count >= 3)
        {
            UpdatedActivePoints = res.Points;
            AppDialog.Show(res.Summary + "\n\nبا بستن پنجره، تغییر روی نقشه اعمال می‌شود.", "اعمال پخ نبش", MessageBoxButton.OK, MessageBoxImage.Information);
        }
    }

    private void BtnStandardizeNW_Click(object sender, RoutedEventArgs e)
    {
        if (_activeFeature.Points.Count < 2)
        {
            AppDialog.Show("نقاط محدوده فعال کافی نیست.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        UpdatedActivePoints = V19ProToolsService.StandardizeVerticesClockwiseNW(_activeFeature.Points, ChkStdUsePPrefix.IsChecked == true);
        AppDialog.Show("گوشه‌های محدوده فعال به صورت ساعتگرد و با شروع از گوشه شمال‌غربی (NW) استانداردسازی شدند.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnScanDuplicates_Click(object sender, RoutedEventArgs e)
    {
        var list = V19ProToolsService.DetectDuplicateParcels(_allFeatures);
        if (list.Count == 0)
        {
            TxtDuplicatesReport.Text = "✅ هیچ پلاک تکراری (همپوشانی بالای ۸۰٪ یا شماره پلاک ثبتی یکسان) در پروژه یافت نشد.";
            return;
        }
        TxtDuplicatesReport.Text = string.Join(Environment.NewLine,
            list.Select((w, i) => $"{i + 1}. ⚠️ «{w.FeatureAName}» و «{w.FeatureBName}» — {w.Reason}"));
    }

    private void BtnCalcArt101_Click(object sender, RoutedEventArgs e)
    {
        if (!PersianTextHelper.TryParseFlexibleDouble(TxtArt101Area.Text, out double area) || area <= 0) return;
        PersianTextHelper.TryParseFlexibleDouble(TxtArt101Passage.Text, out double pPct);
        PersianTextHelper.TryParseFlexibleDouble(TxtArt101Service.Text, out double sPct);
        var res = V19ProToolsService.CalculateArticle101(area, pPct, sPct);
        TxtArt101Result.Text = res.OfficialSummary;
    }

    private void BtnCopyArt101_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(TxtArt101Result.Text) && AppDialog.TryCopyToClipboard(TxtArt101Result.Text))
            AppDialog.Show("متن محاسبه ماده ۱۰۱ در کلیپ‌بورد کپی شد.", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnCalcExcavation_Click(object sender, RoutedEventArgs e)
    {
        if (!PersianTextHelper.TryParseFlexibleDouble(TxtExcDepth.Text, out double depth) || depth <= 0) return;
        if (!PersianTextHelper.TryParseFlexibleDouble(TxtExcSwell.Text, out double swell) || swell < 1.0) swell = 1.25;
        if (!PersianTextHelper.TryParseFlexibleDouble(TxtExcTruck.Text, out double truck) || truck <= 0) truck = 12.0;

        double area = _useGroundArea ? _activeFeature.Metrics.GroundAreaSqMeters : _activeFeature.Metrics.PlanarAreaSqMeters;
        double perim = _useGroundArea ? _activeFeature.Metrics.GroundPerimeterMeters : _activeFeature.Metrics.PlanarPerimeterMeters;
        var res = V19ProToolsService.EstimateExcavation(area, perim, depth, swell, truck);
        TxtExcResult.Text = res.Summary;
    }

    private void BtnCheckSetback_Click(object sender, RoutedEventArgs e)
    {
        if (CmbSetbackRef.SelectedItem is not ComboBoxItem cbi || cbi.Tag is not SurveyFeature refFeat)
        {
            AppDialog.Show("برای کنترل حریم، حداقل یک عارضه مرجع دیگر (مثل خط ساحل یا مسیر رودخانه) در پروژه لازم است.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (!PersianTextHelper.TryParseFlexibleDouble(TxtSetbackMeters.Text, out double req) || req < 0) req = 60;
        var res = V19ProToolsService.ComputeMinimumDistanceToReference(_activeFeature, refFeat, req);
        TxtSetbackResult.Text = res.Summary;
    }

    private void BtnAnalyzeSolar_Click(object sender, RoutedEventArgs e)
    {
        var rep = V19ProToolsService.AnalyzeSolarOrientation(_activeFeature);
        var lines = rep.Edges.Select(ed => $"• ضلع {ed.EdgeLabel} ({ed.LengthMeters:0.00} م) — رو به {ed.FacingDirection} ({ed.AzimuthDegrees:0.#}°): {ed.SunExposureNote}");
        TxtSolarResult.Text = string.Join(Environment.NewLine, lines) + Environment.NewLine + Environment.NewLine + "💡 " + rep.ArchitecturalAdvice;
    }

    private void BtnSmartPasteNewFeature_Click(object sender, RoutedEventArgs e)
    {
        var pts = V19ProToolsService.ParseMessyRawCoordinates(TxtRawPasteInput.Text, _utmZone, _isNorthern);
        if (pts.Count == 0)
        {
            AppDialog.Show("هیچ مختصات معتبری در متن واردشده یافت نشد.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var f = new SurveyFeature
        {
            Name = $"پیست هوشمند ({pts.Count} نقطه)",
            ColorHex = "#10B981",
            IsClosedPolygon = pts.Count >= 3,
            Points = new ObservableCollection<SurveyPoint>(pts)
        };
        f.Metrics = GeometryCalculator.CalculateMetrics(f.Points, f.IsClosedPolygon);
        AddedFeatures.Add(f);
        AppDialog.Show($"تعداد {pts.Count} نقطه با موفقیت استخراج و به عنوان محدوده جدید ثبت شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnSmartPasteAppend_Click(object sender, RoutedEventArgs e)
    {
        var pts = V19ProToolsService.ParseMessyRawCoordinates(TxtRawPasteInput.Text, _utmZone, _isNorthern);
        if (pts.Count == 0)
        {
            AppDialog.Show("هیچ مختصات معتبری در متن واردشده یافت نشد.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var merged = _activeFeature.Points.ToList();
        merged.AddRange(pts);
        GeometryCalculator.ReindexAndRelabel(merged);
        UpdatedActivePoints = merged;
        AppDialog.Show($"تعداد {pts.Count} نقطه به محدوده فعال اضافه شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnInsertSnippet_Click(object sender, RoutedEventArgs e)
    {
        if (LstSnippets.SelectedItem is not ListBoxItem lbi || lbi.Tag is not string body) return;
        _activeFeature.Notes = string.IsNullOrWhiteSpace(_activeFeature.Notes)
            ? body
            : _activeFeature.Notes.TrimEnd() + Environment.NewLine + body;
        ActiveNotesUpdated = true;
        AppDialog.Show("جمله کارشناسی انتخاب‌شده با موفقیت به توضیحات ملک فعال اضافه شد.", "درج شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnCopySnippet_Click(object sender, RoutedEventArgs e)
    {
        if (LstSnippets.SelectedItem is not ListBoxItem lbi || lbi.Tag is not string body) return;
        if (AppDialog.TryCopyToClipboard(body))
            AppDialog.Show("جمله کارشناسی در کلیپ‌بورد کپی شد.", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnOptimizeTour_Click(object sender, RoutedEventArgs e)
    {
        var res = V19ProToolsService.OptimizeFieldTour(_allFeatures, _activeFeature, _utmZone, _isNorthern);
        _lastTourUrl = res.GoogleMapsMultiStopUrl;
        var lines = res.Stops.Select(s => $"{s.Order}. {s.Name} ({s.Lat:0.00000}, {s.Lon:0.00000})" + (s.LegDistanceMeters > 0 ? $" — فاصله از قبلی: {s.LegDistanceMeters:0} م" : " (نقطه شروع)"));
        TxtTourResult.Text = res.Summary + Environment.NewLine + Environment.NewLine + string.Join(Environment.NewLine, lines);
    }

    private void BtnCopyTourLink_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_lastTourUrl))
        {
            AppDialog.Show("ابتدا دکمه «محاسبه کوتاه‌ترین مسیر بازدید» را بزنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (AppDialog.TryCopyToClipboard(_lastTourUrl))
            AppDialog.Show("لینک مسیر چندنقطه‌ای Google Maps در کلیپ‌بورد کپی شد.", "کپی شد", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnShowHistoryDiff_Click(object sender, RoutedEventArgs e)
    {
        if (CmbHistorySnapshot.SelectedItem is not ComboBoxItem cbi || cbi.Tag is not ParcelVersionSnapshot snap)
        {
            AppDialog.Show("نسخه‌ای در تاریخچه این ملک ذخیره نشده است.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        double curArea = _useGroundArea ? _activeFeature.Metrics.GroundAreaSqMeters : _activeFeature.Metrics.PlanarAreaSqMeters;
        double delta = curArea - snap.AreaSqMeters;
        TxtHistoryDiffInfo.Text = $"مقایسه نسخه «{snap.Label}» ({snap.TimestampShamsi}) با وضع فعلی:\nمساحت نسخه قبل: {snap.AreaSqMeters:N2} م² | مساحت فعلی: {curArea:N2} م² | اختلاف: {delta:+0.00;-0.00;0.00} م²\nمرز نسخه قبلی به صورت خط‌چین نارنجی روی نقشه فعال شد.";
        _onVisualDiffRequested?.Invoke(snap.Points, $"{snap.Label} ({snap.TimestampShamsi})");
    }

    private void BtnClearHistoryDiff_Click(object sender, RoutedEventArgs e)
    {
        _onVisualDiffRequested?.Invoke(null, "");
        TxtHistoryDiffInfo.Text = "نمایش خط‌چین مقایسه تاریخچه از روی نقشه پاک شد.";
    }

    private void BtnExportCroquisPngTrans_Click(object sender, RoutedEventArgs e) => ExportCroquisPng(true);
    private void BtnExportCroquisPngWhite_Click(object sender, RoutedEventArgs e) => ExportCroquisPng(false);

    private void ExportCroquisPng(bool transparent)
    {
        var dlg = new SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = $"Croquis_{_activeFeature.EffectiveOwnerName}.png" };
        if (dlg.ShowDialog() != true) return;
        V19ProToolsService.ExportCleanCroquisPng(dlg.FileName, _activeFeature, transparent, _useGroundArea, _persianDigits);
        AppDialog.Show("کروکی تمیز PNG با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnExportCroquisSvg_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "SVG Vector (*.svg)|*.svg", FileName = $"Croquis_{_activeFeature.EffectiveOwnerName}.svg" };
        if (dlg.ShowDialog() != true) return;
        V19ProToolsService.ExportCleanCroquisSvg(dlg.FileName, _activeFeature, _useGroundArea);
        AppDialog.Show("کروکی برداری SVG با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnExportCorridorExcel_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "Excel (*.xlsx)|*.xlsx", FileName = "جدول_تجمیعی_تعریض_محور.xlsx" };
        if (dlg.ShowDialog() != true) return;
        int n = V19ProToolsService.ExportCorridorEncroachmentExcel(dlg.FileName, _allFeatures, _printSettings, _useGroundArea);
        AppDialog.Show($"جدول تجمیعی تعریض برای {n} پلاک با فرمول‌های SUM زنده ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnExportExecCard_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = "کارت_خلاصه_مدیریتی_پروژه.png" };
        if (dlg.ShowDialog() != true) return;
        V19ProToolsService.ExportExecutiveSummaryCardPng(dlg.FileName, _allFeatures, _printSettings, _useGroundArea);
        AppDialog.Show("کارت خلاصه مدیریتی پروژه (PNG) با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnImportCodeToLine_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "فایل نقاط توتال‌استیشن (*.csv;*.txt)|*.csv;*.txt|همه فایل‌ها (*.*)|*.*" };
        if (dlg.ShowDialog() != true) return;
        var imported = V19ProToolsService.ImportCodeToLineFile(dlg.FileName, _utmZone, _isNorthern, ChkCodeToLineClose.IsChecked == true);
        if (imported.Count == 0)
        {
            AppDialog.Show("عارضه معتبری در فایل یافت نشد. فرمت پیشنهادی: P,E,N,Z,Code", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        AddedFeatures.AddRange(imported);
        AppDialog.Show($"تعداد {imported.Count} عارضه به صورت خودکار بر اساس کد برداشت استخراج و به پروژه اضافه شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }


    private void BtnPickArchiveFolder_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFolderDialog { Title = "انتخاب پوشه آرشیو فایل‌های پروژه (.cadproj)" };
        if (dlg.ShowDialog() == true && !string.IsNullOrWhiteSpace(dlg.FolderName))
            TxtArchiveFolder.Text = dlg.FolderName;
    }

    private void BtnSearchArchive_Click(object sender, RoutedEventArgs e)
    {
        string folder = TxtArchiveFolder.Text.Trim();
        if (string.IsNullOrWhiteSpace(folder) || !System.IO.Directory.Exists(folder))
        {
            AppDialog.Show("ابتدا پوشه آرشیو فایل‌های پروژه را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        double? ux = PersianTextHelper.TryParseFlexibleDouble(TxtArchiveUtmX.Text, out double vx) ? vx : null;
        double? uy = PersianTextHelper.TryParseFlexibleDouble(TxtArchiveUtmY.Text, out double vy) ? vy : null;
        double rad = PersianTextHelper.TryParseFlexibleDouble(TxtArchiveRadius.Text, out double vr) && vr > 0 ? vr : 50.0;

        var hits = V19ProToolsService.SearchProjectsArchive(folder, TxtArchiveQuery.Text, ux, uy, rad);
        LstArchiveResults.Items.Clear();
        if (hits.Count == 0)
        {
            LstArchiveResults.Items.Add(new ListBoxItem { Content = "موردی در آرشیو پروژه‌ها یافت نشد." });
            return;
        }
        foreach (var h in hits)
        {
            string distTxt = h.DistanceMeters.HasValue ? $" | فاصله: {h.DistanceMeters.Value:0.0} م" : "";
            string pTxt = string.IsNullOrWhiteSpace(h.ParcelNumber) ? "" : $" | پلاک: {h.ParcelNumber}";
            LstArchiveResults.Items.Add(new ListBoxItem
            {
                Content = $"📁 {h.ProjectFileName}  ←  {h.OwnerName}{pTxt} ({h.AreaSqMeters:N1} m²{distTxt})",
                Tag = h
            });
        }
    }

    private void BtnOpenArchiveMatch_Click(object sender, RoutedEventArgs e)
    {
        if (LstArchiveResults.SelectedItem is not ListBoxItem lbi || lbi.Tag is not ArchiveSearchMatch match)
        {
            AppDialog.Show("یک نتیجه را از لیست انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        ProjectPathToOpen = match.ProjectFilePath;
        Close();
    }

    private void BtnBuildTapeSurvey_Click(object sender, RoutedEventArgs e)
    {
        PersianTextHelper.TryParseFlexibleDouble(TxtTapeA.Text, out double a);
        PersianTextHelper.TryParseFlexibleDouble(TxtTapeB.Text, out double b);
        PersianTextHelper.TryParseFlexibleDouble(TxtTapeC.Text, out double c);
        PersianTextHelper.TryParseFlexibleDouble(TxtTapeD.Text, out double d);
        PersianTextHelper.TryParseFlexibleDouble(TxtTapeDiag.Text, out double diag);
        PersianTextHelper.TryParseFlexibleDouble(TxtTapeRot.Text, out double rot);

        double ox = _activeFeature.Points.Count > 0 ? _activeFeature.Metrics.CentroidX : 317000;
        double oy = _activeFeature.Points.Count > 0 ? _activeFeature.Metrics.CentroidY : 2781000;

        var res = V19ProToolsService.BuildPolygonFromTapeSurvey(
            a, b, c, d, diag, ox, oy, rot, _utmZone, _isNorthern,
            ChkTapeTriangle.IsChecked == true, TxtTapeName.Text);

        TxtTapeResult.Text = res.Message;
        if (res.Feature != null)
        {
            AddedFeatures.Add(res.Feature);
            AppDialog.Show(res.Message, "متراژ دستی", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            AppDialog.Show(res.Message, "خطای هندسی", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnRunAutoSubdiv_Click(object sender, RoutedEventArgs e)
    {
        int n = 4;
        double gross = _useGroundArea ? _activeFeature.Metrics.GroundAreaSqMeters : _activeFeature.Metrics.PlanarAreaSqMeters;
        if (PersianTextHelper.TryParseFlexibleDouble(TxtSubdivTargetArea.Text, out double targetA) && targetA >= 10 && gross > targetA)
            n = Math.Clamp((int)Math.Round(gross / targetA), 2, 50);
        else if (PersianTextHelper.TryParseFlexibleDouble(TxtSubdivCount.Text, out double vn))
            n = Math.Clamp((int)Math.Round(vn), 2, 50);

        PersianTextHelper.TryParseFlexibleDouble(TxtSubdivGap.Text, out double gap);
        int orient = Math.Max(0, CmbSubdivOrientation.SelectedIndex);

        var res = V19ProToolsService.SubdivideParcelIntoNLots(_activeFeature, n, orient, Math.Max(0, gap), _utmZone, _isNorthern);
        TxtSubdivResult.Text = res.Summary;
        if (res.Lots.Count > 0)
        {
            AddedFeatures.AddRange(res.Lots);
            AppDialog.Show(res.Summary, "تفکیک گروهی موفق", MessageBoxButton.OK, MessageBoxImage.Information);
        }
        else
        {
            AppDialog.Show(res.Summary, "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnExportBeforeAfter_Click(object sender, RoutedEventArgs e)
    {
        if (CmbBeforeFeature.SelectedItem is not ComboBoxItem bItem || bItem.Tag is not SurveyFeature beforeF ||
            CmbAfterFeature.SelectedItem is not ComboBoxItem aItem || aItem.Tag is not SurveyFeature afterF)
        {
            AppDialog.Show("لطفاً هر دو محدوده «وضع موجود» و «وضع اصلاحی» را انتخاب کنید.", "توجه", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        var dlg = new SaveFileDialog { Filter = "PNG Image (*.png)|*.png", FileName = $"مقایسه_قبل_و_بعد_{beforeF.EffectiveOwnerName}.png" };
        if (dlg.ShowDialog() != true) return;
        V19ProToolsService.ExportBeforeAfterSheetPng(dlg.FileName, beforeF, afterF, _printSettings, _useGroundArea, _persianDigits);
        AppDialog.Show("برگه رسمی مقایسه «قبل و بعد» با موفقیت ذخیره شد.", "موفق", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();
}
