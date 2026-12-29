using System.Globalization;
using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using NegarestanCAD.Models;

namespace NegarestanCAD.Services;

/// <summary>
/// موتور ساخت و چاپ سند رسمی مهندسی (A4 / A3، عمودی / افقی) با پشتیبانی همزمان از نقشه CAD و ماهواره،
/// چاپ تکی یک مالک یا چاپ گروهی همه محدوده‌های روشن همراه با نام مالک، حریم/عقب‌نشینی و گزارش تداخل
/// </summary>
public static class OfficialPrintService
{
    private const double DipPerMm = 96.0 / 25.4;

    public static Size GetPageSizeDips(PrintSettings settings)
    {
        double wMm = settings.PaperSize == PaperSizeOption.A3 ? 297.0 : 210.0;
        double hMm = settings.PaperSize == PaperSizeOption.A3 ? 420.0 : 297.0;

        if (settings.Orientation == PaperOrientationOption.Landscape)
            (wMm, hMm) = (hMm, wMm);

        return new Size(wMm * DipPerMm, hMm * DipPerMm);
    }

    public static Grid BuildOfficialSheetVisual(
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyPoint> points,
        PolygonMetrics metrics,
        PrintSettings settings,
        bool persianDigits,
        int activeZone = 41,
        bool activeNorthern = true,
        double fallbackLat = 25.135843248135032,
        double fallbackLon = 61.18867633933179,
        IReadOnlyList<SurveyFeature>? featuresToPrint = null,
        IReadOnlyList<FeatureOverlapInfo>? overlaps = null,
        IReadOnlyList<CadDimensionItem>? dimensions = null,
        IReadOnlyList<MapAnnotationPin>? pins = null)
    {
        bool isMultiMode = settings.PrintAllVisibleFeatures && featuresToPrint != null && featuresToPrint.Count > 1;
        var activePrintFeatures = (featuresToPrint != null && featuresToPrint.Count > 0)
            ? featuresToPrint
            : new[]
            {
                new SurveyFeature
                {
                    Name = string.IsNullOrWhiteSpace(settings.OwnerName) ? "محدوده 1" : settings.OwnerName,
                    ColorHex = "#B91C1C",
                    IsVisible = true,
                    IsClosedPolygon = metrics.IsPolygonClosed,
                    Points = new System.Collections.ObjectModel.ObservableCollection<SurveyPoint>(points),
                    Metrics = metrics
                }
            };

        var printOverlaps = isMultiMode && overlaps != null
            ? overlaps
            : Array.Empty<FeatureOverlapInfo>();

        Size pageSize = GetPageSizeDips(settings);
        double margin = 28;

        var root = new Grid
        {
            Width = pageSize.Width,
            Height = pageSize.Height,
            Background = Brushes.White,
            FlowDirection = FlowDirection.RightToLeft,
        };

        TextElement.SetFontFamily(root, App.PersianFontFamily);
        TextElement.SetForeground(root, new SolidColorBrush(Color.FromRgb(15, 23, 42)));

        var outerFrame = new Border
        {
            Margin = new Thickness(margin),
            BorderBrush = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            BorderThickness = new Thickness(2.0),
            Padding = new Thickness(3)
        };

        var innerFrame = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
            BorderThickness = new Thickness(0.8),
            Padding = new Thickness(10)
        };

        var mainLayout = new Grid();
        mainLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        mainLayout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        mainLayout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        if (settings.HasCustomPlotBounds)
        {
            // حالت چاپ کادر دلخواه (Plot Window): فقط نقشه تمام‌صفحه بدون جداول و اطلاعات محدوده‌ها
            string shamsi = string.IsNullOrWhiteSpace(settings.CustomDateShamsi)
                ? PersianTextHelper.GetTodayShamsi(persianDigits) : settings.CustomDateShamsi;
            var plotHeader = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(0, 0, 0, 1),
                Padding = new Thickness(4, 2, 4, 6),
                Child = new DockPanel
                {
                    Children =
                    {
                        new TextBlock
                        {
                            Text = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس" : settings.EngineerOrCompany,
                            FontSize = 11.5, FontWeight = FontWeights.Bold,
                            Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
                            VerticalAlignment = VerticalAlignment.Center
                        },
                        new TextBlock
                        {
                            Text = $"چاپ کادر انتخابی نقشه  |  تاریخ: {shamsi}",
                            FontSize = 10, Foreground = new SolidColorBrush(Color.FromRgb(71, 85, 105)),
                            HorizontalAlignment = HorizontalAlignment.Left,
                            VerticalAlignment = VerticalAlignment.Center
                        }
                    }
                }
            };
            DockPanel.SetDock(plotHeader.Child is DockPanel dp && dp.Children.Count > 1 ? dp.Children[1] : new UIElement(), Dock.Left);
            Grid.SetRow(plotHeader, 0);
            mainLayout.Children.Add(plotHeader);

            UIElement cleanMapArea = BuildMapsArea(
                cadModel, Array.Empty<SurveyFeature>(), Array.Empty<FeatureOverlapInfo>(),
                false, settings, persianDigits, activeZone, activeNorthern, fallbackLat, fallbackLon, dimensions, pins);
            var mapWrapper = new Border { Margin = new Thickness(0, 6, 0, 4), Child = cleanMapArea };
            Grid.SetRow(mapWrapper, 1);
            mainLayout.Children.Add(mapWrapper);
        }
        else
        {
            var headerBlock = BuildHeaderCartouche(settings, points, metrics, persianDigits, activeZone, activeNorthern, isMultiMode, activePrintFeatures.Count);
            Grid.SetRow(headerBlock, 0);
            mainLayout.Children.Add(headerBlock);

            var bodyGrid = new Grid { Margin = new Thickness(0, 8, 0, 8) };
            bool isLandscape = settings.Orientation == PaperOrientationOption.Landscape;
            bool hideSideTables = settings.FullWidthMapLayout || (!isMultiMode && !settings.ShowCoordinatesTable && !settings.ShowEdgesTable && !settings.ShowParcelAnalysisInPrint);

            if (!hideSideTables)
            {
                if (isLandscape)
                {
                    bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.65, GridUnitType.Star) });
                    bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
                    bodyGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
                }
                else
                {
                    bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.38, GridUnitType.Star) });
                    bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(10) });
                    bodyGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1.0, GridUnitType.Star) });
                }
            }

            UIElement mapArea = BuildMapsArea(cadModel, activePrintFeatures, printOverlaps, isMultiMode, settings, persianDigits, activeZone, activeNorthern, fallbackLat, fallbackLon, dimensions, pins);
            UIElement rawTablesPanel = isMultiMode
                ? BuildMultiFeatureSummaryPanel(activePrintFeatures, printOverlaps, settings, persianDigits)
                : BuildTablesPanel(points, metrics, settings, persianDigits, activePrintFeatures.FirstOrDefault());

            UIElement tablesPanel = rawTablesPanel;
            if (!isMultiMode && settings.ShowParcelAnalysisInPrint && activePrintFeatures.Count > 0)
            {
                var targetFeat = activePrintFeatures[0];
                var ctx = GeometryAnalysisService.AnalyzeParcelContext(targetFeat, activePrintFeatures, cadModel);
                string autoDesc = GeometryAnalysisService.BuildAutoParcelDescription(ctx, persianDigits);
                string manualNotes = !string.IsNullOrWhiteSpace(targetFeat.Notes) ? targetFeat.Notes : settings.Notes;
                string combined = string.Join(Environment.NewLine, new[] { autoDesc, manualNotes }.Where(s => !string.IsNullOrWhiteSpace(s)));
                if (!string.IsNullOrWhiteSpace(combined))
                {
                    var stack = new StackPanel();
                    stack.Children.Add(rawTablesPanel);
                    if (targetFeat.ReformAreaSqMeters > 0.01)
                    {
                        double grossA = settings.UseGroundArea ? targetFeat.Metrics.GroundAreaSqMeters : targetFeat.Metrics.PlanarAreaSqMeters;
                        double dedA = Math.Min(grossA, targetFeat.ReformAreaSqMeters);
                        double netA = Math.Max(0, grossA - dedA);
                        double dedPct = grossA > 0.01 ? (dedA / grossA) * 100.0 : 0.0;
                        string FmtA(double v) => persianDigits ? PersianTextHelper.ToPersianDigits($"{v:N2}") : $"{v:N2}";

                        var cmpGrid = new Grid();
                        for (int ci = 0; ci < 4; ci++) cmpGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        cmpGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                        cmpGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

                        string[] hdrs = { "مساحت وضع موجود", "کسری اصلاحی معبر", "درصد کسری", "مساحت خالص بلامانع" };
                        string[] vals = { $"{FmtA(grossA)} م²", $"{FmtA(dedA)} م²", $"{FmtA(dedPct)}٪", $"{FmtA(netA)} م²" };
                        Color[] valCols = { Color.FromRgb(15, 23, 42), Color.FromRgb(185, 28, 28), Color.FromRgb(180, 83, 9), Color.FromRgb(4, 120, 87) };

                        for (int ci = 0; ci < 4; ci++)
                        {
                            var hCell = new Border
                            {
                                Background = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
                                BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                                BorderThickness = new Thickness(0.5),
                                Padding = new Thickness(4, 3, 4, 3),
                                Child = new TextBlock { Text = hdrs[ci], FontSize = 7.6, FontWeight = FontWeights.Bold, Foreground = Brushes.White, TextAlignment = TextAlignment.Center }
                            };
                            Grid.SetRow(hCell, 0); Grid.SetColumn(hCell, ci);
                            cmpGrid.Children.Add(hCell);

                            var vCell = new Border
                            {
                                Background = Brushes.White,
                                BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                                BorderThickness = new Thickness(0.5),
                                Padding = new Thickness(4, 3, 4, 3),
                                Child = new TextBlock { Text = vals[ci], FontSize = 8.0, FontWeight = FontWeights.Bold, Foreground = new SolidColorBrush(valCols[ci]), TextAlignment = TextAlignment.Center }
                            };
                            Grid.SetRow(vCell, 1); Grid.SetColumn(vCell, ci);
                            cmpGrid.Children.Add(vCell);
                        }
                        stack.Children.Add(new Border { Margin = new Thickness(0, 6, 0, 0), Child = cmpGrid });
                    }
                    stack.Children.Add(new Border
                    {
                        Margin = new Thickness(0, 6, 0, 0),
                        Padding = new Thickness(7, 5, 7, 5),
                        Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
                        BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                        BorderThickness = new Thickness(0.8),
                        CornerRadius = new CornerRadius(3),
                        Child = new StackPanel
                        {
                            Children =
                            {
                                new TextBlock
                                {
                                    Text = "تحلیل فنی ملک، وضعیت معبر/اصلاحی و توضیحات:",
                                    FontSize = 8.8, FontWeight = FontWeights.Bold,
                                    Foreground = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
                                    Margin = new Thickness(0, 0, 0, 2)
                                },
                                new TextBlock
                                {
                                    Text = persianDigits ? PersianTextHelper.ToPersianDigits(combined) : combined,
                                    FontSize = 8.2, TextWrapping = TextWrapping.Wrap,
                                    Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59))
                                }
                            }
                        }
                    });
                    tablesPanel = stack;
                }
            }

            if (!hideSideTables)
            {
                if (isLandscape)
                {
                    Grid.SetColumn(mapArea, 0);
                    Grid.SetColumn(tablesPanel, 2);
                }
                else
                {
                    Grid.SetRow(mapArea, 0);
                    Grid.SetRow(tablesPanel, 2);
                }
                bodyGrid.Children.Add(mapArea);
                bodyGrid.Children.Add(tablesPanel);
            }
            else
            {
                bodyGrid.Children.Add(mapArea);
            }
            Grid.SetRow(bodyGrid, 1);
            mainLayout.Children.Add(bodyGrid);

            var footer = isMultiMode
                ? BuildMultiFooterBlock(settings, activePrintFeatures, printOverlaps, persianDigits)
                : BuildFooterBlock(settings, metrics, persianDigits, activePrintFeatures.FirstOrDefault());
            Grid.SetRow(footer, 2);
            mainLayout.Children.Add(footer);
        }

        innerFrame.Child = mainLayout;
        outerFrame.Child = innerFrame;
        root.Children.Add(outerFrame);

        // واترمارک امنیتی مورب (در صورت فعال بودن)
        if (!string.IsNullOrWhiteSpace(settings.WatermarkText))
        {
            string wmText = persianDigits ? PersianTextHelper.ToPersianDigits(settings.WatermarkText.Trim()) : settings.WatermarkText.Trim();
            var wmBlock = new TextBlock
            {
                Text = wmText,
                FontSize = settings.PaperSize == PaperSizeOption.A3 ? 64 : 48,
                FontWeight = FontWeights.ExtraBold,
                Foreground = new SolidColorBrush(Color.FromArgb(30, 15, 23, 42)),
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
                TextAlignment = TextAlignment.Center,
                IsHitTestVisible = false,
                RenderTransformOrigin = new Point(0.5, 0.5),
                RenderTransform = new RotateTransform(-32)
            };
            root.Children.Add(wmBlock);
        }

        // برچسب کد رهگیری / شماره نامه در پایین راست صفحه
        if (!string.IsNullOrWhiteSpace(settings.TrackingCode))
        {
            string trk = persianDigits ? PersianTextHelper.ToPersianDigits(settings.TrackingCode.Trim()) : settings.TrackingCode.Trim();
            var trkBlock = new TextBlock
            {
                Text = $"کد رهگیری / شماره نامه: {trk}",
                FontSize = 8.2,
                FontWeight = FontWeights.SemiBold,
                Foreground = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Bottom,
                Margin = new Thickness(margin + 4, 0, margin + 4, 9)
            };
            root.Children.Add(trkBlock);
        }

        // پاورقی ثابت و ظریف توسعه‌دهنده در گوشه پایین صفحه
        var devCredit = new TextBlock
        {
            Text = "توسعه یافته توسط شهرداری بریس",
            FontSize = 7.8,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(margin + 4, 0, margin + 4, 9)
        };
        root.Children.Add(devCredit);

        root.Measure(pageSize);
        root.Arrange(new Rect(new Point(0, 0), pageSize));
        root.UpdateLayout();

        return root;
    }

    private static UIElement BuildMapsArea(
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature> features,
        IReadOnlyList<FeatureOverlapInfo> overlaps,
        bool isMultiMode,
        PrintSettings settings,
        bool persianDigits,
        int activeZone,
        bool activeNorthern,
        double fallbackLat,
        double fallbackLon,
        IReadOnlyList<CadDimensionItem>? dimensions,
        IReadOnlyList<MapAnnotationPin>? pins)
    {
        PrintMapMode effectiveMode = settings.MapMode;
        if (effectiveMode == PrintMapMode.BothSideBySide && (cadModel == null || !cadModel.HasGeometry) && !settings.IncludeDwgUnderlay)
            effectiveMode = PrintMapMode.SatelliteOnly;

        Border WrapMap(UIElement child, string titleBadge)
        {
            var container = new Grid();
            container.Children.Add(child);

            var badge = new Border
            {
                Background = new SolidColorBrush(Color.FromArgb(215, 15, 23, 42)),
                CornerRadius = new CornerRadius(3),
                Padding = new Thickness(7, 2, 7, 2),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(6),
                Child = new TextBlock
                {
                    Text = titleBadge,
                    Foreground = Brushes.White,
                    FontSize = 8.5,
                    FontWeight = FontWeights.SemiBold
                }
            };
            container.Children.Add(badge);

            return new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                BorderThickness = new Thickness(1.0),
                Background = Brushes.White,
                Child = container
            };
        }

        if (effectiveMode == PrintMapMode.CadOnly)
        {
            return WrapMap(new PrintCadMapElement(cadModel, features, overlaps, isMultiMode, settings, persianDigits, dimensions, pins), "نقشه کدی (CAD / UTM)");
        }

        if (effectiveMode == PrintMapMode.SatelliteOnly)
        {
            return WrapMap(
                new PrintSatelliteMapElement(features, overlaps, isMultiMode, settings, persianDigits, activeZone, activeNorthern, fallbackLat, fallbackLon, dimensions, pins),
                "تصویر ماهواره‌ای زمین");
        }

        var split = new Grid();
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
        split.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var cadBox = WrapMap(new PrintCadMapElement(cadModel, features, overlaps, isMultiMode, settings, persianDigits, dimensions, pins), "نقشه کدی (CAD / UTM)");
        var satBox = WrapMap(
            new PrintSatelliteMapElement(features, overlaps, isMultiMode, settings, persianDigits, activeZone, activeNorthern, fallbackLat, fallbackLon, dimensions, pins),
            "تصویر ماهواره‌ای زمین");

        Grid.SetColumn(cadBox, 0);
        Grid.SetColumn(satBox, 2);
        split.Children.Add(cadBox);
        split.Children.Add(satBox);
        return split;
    }

    public static bool PrintSheet(
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyPoint> points,
        PolygonMetrics metrics,
        PrintSettings settings,
        bool persianDigits,
        int activeZone = 41,
        bool activeNorthern = true,
        double fallbackLat = 25.135843248135032,
        double fallbackLon = 61.18867633933179,
        IReadOnlyList<SurveyFeature>? featuresToPrint = null,
        IReadOnlyList<FeatureOverlapInfo>? overlaps = null,
        IReadOnlyList<CadDimensionItem>? dimensions = null,
        IReadOnlyList<MapAnnotationPin>? pins = null)
    {
        var dlg = new PrintDialog();
        dlg.PrintTicket.PageOrientation = settings.Orientation == PaperOrientationOption.Landscape
            ? PageOrientation.Landscape
            : PageOrientation.Portrait;
        dlg.PrintTicket.PageMediaSize = settings.PaperSize == PaperSizeOption.A3
            ? new PageMediaSize(PageMediaSizeName.ISOA3)
            : new PageMediaSize(PageMediaSizeName.ISOA4);

        if (dlg.ShowDialog() != true)
            return false;

        Size targetSize = GetPageSizeDips(settings);
        Grid sheet = BuildOfficialSheetVisual(cadModel, points, metrics, settings, persianDigits, activeZone, activeNorthern, fallbackLat, fallbackLon, featuresToPrint, overlaps, dimensions, pins);

        var fixedDoc = new FixedDocument();
        fixedDoc.DocumentPaginator.PageSize = targetSize;

        var page = new FixedPage { Width = targetSize.Width, Height = targetSize.Height };
        page.Children.Add(sheet);
        page.Measure(targetSize);
        page.Arrange(new Rect(new Point(0, 0), targetSize));
        page.UpdateLayout();

        var pageContent = new PageContent();
        ((IAddChild)pageContent).AddChild(page);
        fixedDoc.Pages.Add(pageContent);

        var singleFeat = featuresToPrint?.FirstOrDefault();
        if (settings.ShowAttachmentsPage && singleFeat != null && singleFeat.Attachments.Count > 0)
        {
            var attGrid = BuildAttachmentsPageVisual(singleFeat, settings, persianDigits);
            attGrid.Measure(targetSize);
            attGrid.Arrange(new Rect(0, 0, targetSize.Width, targetSize.Height));
            attGrid.UpdateLayout();
            var page2 = new FixedPage { Width = targetSize.Width, Height = targetSize.Height };
            page2.Children.Add(attGrid);
            var pc2 = new PageContent();
            ((IAddChild)pc2).AddChild(page2);
            fixedDoc.Pages.Add(pc2);
        }

        dlg.PrintDocument(fixedDoc.DocumentPaginator, settings.ProjectTitle);
        return true;
    }

    public static void ExportSheetToPng(
        string filePath,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyPoint> points,
        PolygonMetrics metrics,
        PrintSettings settings,
        bool persianDigits,
        int activeZone = 41,
        bool activeNorthern = true,
        double fallbackLat = 25.135843248135032,
        double fallbackLon = 61.18867633933179,
        IReadOnlyList<SurveyFeature>? featuresToPrint = null,
        IReadOnlyList<FeatureOverlapInfo>? overlaps = null,
        IReadOnlyList<CadDimensionItem>? dimensions = null,
        IReadOnlyList<MapAnnotationPin>? pins = null)
    {
        Size size = GetPageSizeDips(settings);
        Grid sheet = BuildOfficialSheetVisual(cadModel, points, metrics, settings, persianDigits, activeZone, activeNorthern, fallbackLat, fallbackLon, featuresToPrint, overlaps, dimensions, pins);

        const double dpi = 300.0;
        double scale = dpi / 96.0;
        int pxW = (int)Math.Ceiling(size.Width * scale);
        int pxH = (int)Math.Ceiling(size.Height * scale);

        var rtb = new RenderTargetBitmap(pxW, pxH, dpi, dpi, PixelFormats.Pbgra32);
        rtb.Render(sheet);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(filePath);
        encoder.Save(fs);
    }

    private static UIElement BuildHeaderCartouche(
        PrintSettings settings,
        IReadOnlyList<SurveyPoint> points,
        PolygonMetrics metrics,
        bool persianDigits,
        int activeZone,
        bool activeNorthern,
        bool isMultiMode,
        int featureCount)
    {
        var border = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
            BorderThickness = new Thickness(1.2),
            Background = new SolidColorBrush(Color.FromRgb(248, 250, 252)),
            Padding = new Thickness(10, 6, 10, 6)
        };

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        if (!string.IsNullOrWhiteSpace(settings.LogoPath) && File.Exists(settings.LogoPath))
        {
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(settings.LogoPath, UriKind.Absolute);
                bmp.EndInit();

                var img = new Image
                {
                    Source = bmp,
                    MaxHeight = 52,
                    MaxWidth = 90,
                    Margin = new Thickness(0, 0, 12, 0),
                    Stretch = Stretch.Uniform
                };
                Grid.SetColumn(img, 0);
                grid.Children.Add(img);
            }
            catch { }
        }

        var centerStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
        centerStack.Children.Add(new TextBlock
        {
            Text = string.IsNullOrWhiteSpace(settings.ProjectTitle) ? "نقشه تفکیکی و تعیین محدوده UTM" : settings.ProjectTitle,
            FontSize = 15,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42))
        });

        var metaParts = new List<string>();
        if (isMultiMode)
            metaParts.Add($"گزارش تطبیقی {featureCount} محدوده / مالک");
        if (!string.IsNullOrWhiteSpace(settings.OwnerName)) metaParts.Add($"مالک / متقاضی: {settings.OwnerName}");
        if (!string.IsNullOrWhiteSpace(settings.PhoneNumber)) metaParts.Add($"تماس: {settings.PhoneNumber}");
        if (!string.IsNullOrWhiteSpace(settings.ParcelNumber)) metaParts.Add($"پلاک ثبتی: {settings.ParcelNumber}");
        if (!string.IsNullOrWhiteSpace(settings.LandUse)) metaParts.Add($"کاربری: {settings.LandUse}");
        if (!string.IsNullOrWhiteSpace(settings.LocationAddress)) metaParts.Add($"نشانی: {settings.LocationAddress}");

        if (metaParts.Count > 0)
        {
            centerStack.Children.Add(new TextBlock
            {
                Text = string.Join("   |   ", metaParts),
                FontSize = 10.5,
                Margin = new Thickness(0, 3, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85))
            });
        }
        Grid.SetColumn(centerStack, 1);
        grid.Children.Add(centerStack);

        string zoneStr = points.Count > 0 ? points[0].ZoneDisplay : $"{activeZone}{(activeNorthern ? "N" : "S")}";
        string dateStr = string.IsNullOrWhiteSpace(settings.CustomDateShamsi)
            ? PersianTextHelper.GetTodayShamsi(persianDigits)
            : settings.CustomDateShamsi;

        var rightStack = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0) };
        rightStack.Children.Add(new TextBlock { Text = $"تاریخ: {dateStr}", FontSize = 10, FontWeight = FontWeights.SemiBold });
        rightStack.Children.Add(new TextBlock { Text = $"سیستم مختصات: WGS84 / UTM {zoneStr}", FontSize = 9.5, Foreground = Brushes.DimGray });
        if (!string.IsNullOrWhiteSpace(settings.ScaleLabelOverride))
            rightStack.Children.Add(new TextBlock { Text = $"مقیاس: {settings.ScaleLabelOverride}", FontSize = 9.5, FontWeight = FontWeights.SemiBold });

        Grid.SetColumn(rightStack, 2);
        grid.Children.Add(rightStack);

        border.Child = grid;
        return border;
    }

    private static UIElement BuildMultiFeatureSummaryPanel(
        IReadOnlyList<SurveyFeature> features,
        IReadOnlyList<FeatureOverlapInfo> overlaps,
        PrintSettings settings,
        bool persianDigits)
    {
        var stack = new StackPanel();
        stack.Children.Add(BuildSectionHeader("جدول خلاصه محدوده‌ها و مالکین"));

        var grid = BuildTableGrid(new[] { "رنگ", "نام مالک / محدوده", "نوع", "مساحت / طول", "محیط (m)" });
        int maxRows = Math.Min(features.Count, 26);

        for (int i = 0; i < maxRows; i++)
        {
            var f = features[i];
            int rowIdx = i + 1;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var bg = i % 2 == 1 ? new SolidColorBrush(Color.FromRgb(248, 250, 252)) : Brushes.White;

            Color c = ParseColor(f.ColorHex, Color.FromRgb(2, 132, 199));
            var swatchBorder = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(0.5),
                Background = bg,
                Padding = new Thickness(4, 2, 4, 2),
                Child = new Border
                {
                    Width = 14,
                    Height = 10,
                    CornerRadius = new CornerRadius(2),
                    Background = new SolidColorBrush(c),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Grid.SetRow(swatchBorder, rowIdx);
            Grid.SetColumn(swatchBorder, 0);
            grid.Children.Add(swatchBorder);

            double perim = settings.UseGroundArea ? f.Metrics.GroundPerimeterMeters : f.Metrics.PlanarPerimeterMeters;
            string mainVal = f.Metrics.IsPolygonClosed
                ? $"{PersianTextHelper.FormatNumber(settings.UseGroundArea ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters, 2, persianDigits)} m²"
                : $"{PersianTextHelper.FormatNumber(perim, 2, persianDigits)} m";

            string[] vals = { f.Name, f.TypeBadge, mainVal, PersianTextHelper.FormatNumber(perim, 2, persianDigits) };
            for (int col = 0; col < vals.Length; col++)
            {
                var cell = new Border
                {
                    BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                    BorderThickness = new Thickness(0.5),
                    Background = bg,
                    Padding = new Thickness(4, 2, 4, 2),
                    Child = new TextBlock
                    {
                        Text = vals[col],
                        FontSize = 8.5,
                        FlowDirection = col >= 2 ? FlowDirection.LeftToRight : FlowDirection.RightToLeft,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        FontWeight = col == 0 ? FontWeights.Bold : FontWeights.Normal
                    }
                };
                Grid.SetRow(cell, rowIdx);
                Grid.SetColumn(cell, col + 1);
                grid.Children.Add(cell);
            }
        }
        stack.Children.Add(grid);

        if (overlaps.Count > 0)
        {
            stack.Children.Add(new Border { Height = 8 });
            stack.Children.Add(BuildSectionHeader("گزارش تداخل (همپوشانی) املاک"));
            var ovGrid = BuildTableGrid(new[] { "ملک اول", "ملک دوم", "مساحت تداخل (m²)" });
            for (int i = 0; i < Math.Min(overlaps.Count, 12); i++)
            {
                var ov = overlaps[i];
                AddTableRow(ovGrid, i, new[]
                {
                    ov.FeatureAName,
                    ov.FeatureBName,
                    PersianTextHelper.FormatNumber(ov.OverlapAreaSqMeters, 2, persianDigits)
                });
            }
            stack.Children.Add(ovGrid);
        }

        return stack;
    }

    private static UIElement BuildTablesPanel(
        IReadOnlyList<SurveyPoint> points,
        PolygonMetrics metrics,
        PrintSettings settings,
        bool persianDigits,
        SurveyFeature? singleFeature)
    {
        var stack = new StackPanel();

        if (settings.ShowCoordinatesTable)
        {
            stack.Children.Add(BuildSectionHeader("جدول مختصات گوشه‌ها (UTM و جغرافیایی)"));
            var coordGrid = BuildTableGrid(new[] { "نقطه", "X (Easting)", "Y (Northing)", "عرض (Lat)", "طول (Lon)" });

            int maxRows = Math.Min(points.Count, 28);
            for (int i = 0; i < maxRows; i++)
            {
                var p = points[i];
                AddTableRow(coordGrid, i, new[]
                {
                    p.Label,
                    PersianTextHelper.FormatPlainNumber(p.Easting, 3, persianDigits),
                    PersianTextHelper.FormatPlainNumber(p.Northing, 3, persianDigits),
                    PersianTextHelper.FormatPlainNumber(p.Latitude, 6, persianDigits),
                    PersianTextHelper.FormatPlainNumber(p.Longitude, 6, persianDigits)
                });
            }
            stack.Children.Add(coordGrid);
        }

        if (settings.ShowEdgesTable && metrics.Edges.Count > 0)
        {
            stack.Children.Add(new Border { Height = 8 });
            stack.Children.Add(BuildSectionHeader("جدول طول اضلاع و آزیموت"));

            var edgeGrid = BuildTableGrid(new[] { "ضلع", "طول (متر)", "آزیموت" });
            int maxEdges = Math.Min(metrics.Edges.Count, 28);
            for (int i = 0; i < maxEdges; i++)
            {
                var e = metrics.Edges[i];
                double len = settings.UseGroundArea ? e.GroundLengthMeters : e.PlanarLengthMeters;
                AddTableRow(edgeGrid, i, new[]
                {
                    e.EdgeName,
                    PersianTextHelper.FormatNumber(len, 2, persianDigits),
                    $"{PersianTextHelper.FormatPlainNumber(e.AzimuthDegrees, 1, persianDigits)}°"
                });
            }
            stack.Children.Add(edgeGrid);
        }

        if (singleFeature != null && settings.ShowOffsetBuffers && Math.Abs(singleFeature.OffsetMeters) > 1e-4 && singleFeature.OffsetPolygon.Count >= 3)
        {
            stack.Children.Add(new Border { Height = 8 });
            string offTitle = singleFeature.OffsetMeters >= 0 ? "حریم بیرونی (Offset)" : "عقب‌نشینی داخلی (Setback)";
            stack.Children.Add(new Border
            {
                Background = new SolidColorBrush(Color.FromRgb(255, 247, 237)),
                BorderBrush = new SolidColorBrush(Color.FromRgb(234, 88, 12)),
                BorderThickness = new Thickness(0.8),
                Padding = new Thickness(6, 4, 6, 4),
                Child = new TextBlock
                {
                    Text = $"{offTitle}: {PersianTextHelper.FormatPlainNumber(Math.Abs(singleFeature.OffsetMeters), 2, persianDigits)} متر  |  مساحت نوار حریم/عقب‌نشینی: {PersianTextHelper.FormatNumber(singleFeature.OffsetAreaDeltaSqMeters, 2, persianDigits)} مترمربع",
                    FontSize = 8.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = new SolidColorBrush(Color.FromRgb(154, 52, 18)),
                    TextWrapping = TextWrapping.Wrap
                }
            });
        }

        return stack;
    }

    private static UIElement BuildMultiFooterBlock(
        PrintSettings settings,
        IReadOnlyList<SurveyFeature> features,
        IReadOnlyList<FeatureOverlapInfo> overlaps,
        bool persianDigits)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        double totalArea = features.Where(f => f.Metrics.IsPolygonClosed)
            .Sum(f => settings.UseGroundArea ? f.Metrics.GroundAreaSqMeters : f.Metrics.PlanarAreaSqMeters);
        double totalOverlap = overlaps.Sum(o => o.OverlapAreaSqMeters);

        var summaryBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
            Padding = new Thickness(10, 6, 10, 6)
        };

        var sumStack = new StackPanel();
        sumStack.Children.Add(new TextBlock
        {
            Text = $"تعداد محدوده‌ها: {features.Count}   |   مجموع مساحت محدوده‌های بسته: {PersianTextHelper.FormatNumber(totalArea, 2, persianDigits)} مترمربع ({PersianTextHelper.FormatPlainNumber(totalArea / 10000.0, 4, persianDigits)} هکتار)",
            FontSize = 10.5,
            FontWeight = FontWeights.Bold,
            Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42))
        });

        string overlapLine = overlaps.Count > 0
            ? $"⚠️ تعداد تداخل شناسایی‌شده: {overlaps.Count} مورد (مجموع مساحت همپوشانی: {PersianTextHelper.FormatNumber(totalOverlap, 2, persianDigits)} مترمربع)"
            : "✓ هیچ همپوشانی (تداخل) بین محدوده‌های بسته شناسایی نشد.";
        sumStack.Children.Add(new TextBlock
        {
            Text = overlapLine,
            FontSize = 9.5,
            Margin = new Thickness(0, 3, 0, 0),
            Foreground = overlaps.Count > 0 ? new SolidColorBrush(Color.FromRgb(185, 28, 28)) : new SolidColorBrush(Color.FromRgb(21, 128, 61)),
            FontWeight = FontWeights.SemiBold
        });

        if (!string.IsNullOrWhiteSpace(settings.Notes))
        {
            sumStack.Children.Add(new TextBlock
            {
                Text = $"توضیحات: {settings.Notes}",
                FontSize = 9,
                Margin = new Thickness(0, 3, 0, 0),
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap
            });
        }

        summaryBorder.Child = sumStack;
        Grid.SetColumn(summaryBorder, 0);
        grid.Children.Add(summaryBorder);

        var sigBorder = BuildSignatureBlock(settings);
        Grid.SetColumn(sigBorder, 2);
        grid.Children.Add(sigBorder);

        return grid;
    }

    private static UIElement BuildFooterBlock(PrintSettings settings, PolygonMetrics metrics, bool persianDigits, SurveyFeature? singleFeature)
    {
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.6, GridUnitType.Star) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(10) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.0, GridUnitType.Star) });
        bool hasMapsQr = settings.ShowQrCode && singleFeature != null && singleFeature.Points.Count > 0;
        bool hasGeoQr = settings.ShowGeoJsonQrCode && singleFeature != null && singleFeature.Points.Count > 0;
        bool hasQr = hasMapsQr || hasGeoQr;
        if (hasQr)
        {
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(8) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        }

        double area = settings.UseGroundArea ? metrics.GroundAreaSqMeters : metrics.PlanarAreaSqMeters;
        double hectares = area / 10000.0;
        double perim = settings.UseGroundArea ? metrics.GroundPerimeterMeters : metrics.PlanarPerimeterMeters;
        string areaKind = settings.UseGroundArea ? "واقعی روی زمین (با ضریب مقیاس UTM)" : "مسطح کدی (Planar UTM)";

        var summaryBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
            BorderThickness = new Thickness(1),
            Background = new SolidColorBrush(Color.FromRgb(241, 245, 249)),
            Padding = new Thickness(10, 6, 10, 6)
        };

        var sumStack = new StackPanel();
        if (metrics.IsPolygonClosed)
        {
            sumStack.Children.Add(new TextBlock
            {
                Text = $"مساحت کل ({areaKind}):  {PersianTextHelper.FormatNumber(area, 2, persianDigits)} مترمربع   ({PersianTextHelper.FormatPlainNumber(hectares, 4, persianDigits)} هکتار)",
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42))
            });
            sumStack.Children.Add(new TextBlock
            {
                Text = $"محیط کل: {PersianTextHelper.FormatNumber(perim, 2, persianDigits)} متر   |   ضریب مقیاس UTM: {PersianTextHelper.FormatPlainNumber(metrics.AverageScaleFactor, 6, persianDigits)}   |   مساحت مسطح UTM: {PersianTextHelper.FormatNumber(metrics.PlanarAreaSqMeters, 2, persianDigits)} مترمربع",
                FontSize = 9.5,
                Margin = new Thickness(0, 3, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85))
            });
            if (singleFeature != null && singleFeature.ReformAreaSqMeters > 0.01)
            {
                sumStack.Children.Add(new TextBlock
                {
                    Text = $"اصلاحی / در مسیر تعریض ({Math.Abs(singleFeature.OffsetMeters):0.##} متر): {PersianTextHelper.FormatNumber(singleFeature.ReformAreaSqMeters, 2, persianDigits)} مترمربع   |   باقیمانده مفید ملک: {PersianTextHelper.FormatNumber(singleFeature.NetRemainingAreaSqMeters, 2, persianDigits)} مترمربع",
                    FontSize = 9.5,
                    FontWeight = FontWeights.SemiBold,
                    Margin = new Thickness(0, 2, 0, 0),
                    Foreground = new SolidColorBrush(Color.FromRgb(185, 28, 28))
                });
            }
        }
        else
        {
            sumStack.Children.Add(new TextBlock
            {
                Text = $"طول کل مسیر ({areaKind}):  {PersianTextHelper.FormatNumber(perim, 2, persianDigits)} متر   ({PersianTextHelper.FormatPlainNumber(perim / 1000.0, 3, persianDigits)} کیلومتر)",
                FontSize = 11,
                FontWeight = FontWeights.Bold,
                Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42))
            });
            sumStack.Children.Add(new TextBlock
            {
                Text = $"طول مسطح UTM: {PersianTextHelper.FormatNumber(metrics.PlanarPerimeterMeters, 2, persianDigits)} متر   |   ضریب مقیاس UTM: {PersianTextHelper.FormatPlainNumber(metrics.AverageScaleFactor, 6, persianDigits)}   |   حالت: مسیر باز (بدون محاسبه مساحت)",
                FontSize = 9.5,
                Margin = new Thickness(0, 3, 0, 0),
                Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85))
            });
        }

        if (!string.IsNullOrWhiteSpace(settings.Notes))
        {
            sumStack.Children.Add(new TextBlock
            {
                Text = $"توضیحات: {settings.Notes}",
                FontSize = 9,
                Margin = new Thickness(0, 3, 0, 0),
                Foreground = Brushes.DimGray,
                TextWrapping = TextWrapping.Wrap
            });
        }
        summaryBorder.Child = sumStack;
        Grid.SetColumn(summaryBorder, 0);
        grid.Children.Add(summaryBorder);

        var sigBorder = BuildSignatureBlock(settings);
        Grid.SetColumn(sigBorder, 2);
        grid.Children.Add(sigBorder);

                if (hasQr && singleFeature != null)
        {
            var qrRow = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };

            if (hasMapsQr)
            {
                double cLat = singleFeature.Points.Average(p => p.Latitude);
                double cLon = singleFeature.Points.Average(p => p.Longitude);
                string mapsUrl = $"https://maps.google.com/?q={cLat.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)},{cLon.ToString("F6", System.Globalization.CultureInfo.InvariantCulture)}";
                var qrImg = QrCodeGeneratorService.CreateQrDrawingImage(mapsUrl);
                if (qrImg != null)
                {
                    var qrBorder = new Border
                    {
                        BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                        BorderThickness = new Thickness(0.8),
                        Background = Brushes.White,
                        Padding = new Thickness(4),
                        Margin = new Thickness(0, 0, hasGeoQr ? 5 : 0, 0)
                    };
                    var qrStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    qrStack.Children.Add(new Image { Source = qrImg, Width = 54, Height = 54, Stretch = Stretch.Uniform });
                    qrStack.Children.Add(new TextBlock
                    {
                        Text = "گوگل‌مپ (مرکز)",
                        FontSize = 7.0,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                    qrBorder.Child = qrStack;
                    qrRow.Children.Add(qrBorder);
                }
            }

            if (hasGeoQr)
            {
                string geoUrl = QrCodeGeneratorService.BuildGeoJsonIoUrl(singleFeature.Points, singleFeature.IsClosedPolygon);
                var geoImg = QrCodeGeneratorService.CreateQrDrawingImage(geoUrl);
                if (geoImg != null)
                {
                    var geoBorder = new Border
                    {
                        BorderBrush = new SolidColorBrush(Color.FromRgb(14, 165, 233)),
                        BorderThickness = new Thickness(0.9),
                        Background = Brushes.White,
                        Padding = new Thickness(4)
                    };
                    var geoStack = new StackPanel { HorizontalAlignment = HorizontalAlignment.Center };
                    geoStack.Children.Add(new Image { Source = geoImg, Width = 54, Height = 54, Stretch = Stretch.Uniform });
                    geoStack.Children.Add(new TextBlock
                    {
                        Text = "محدوده (گوشه‌ها)",
                        FontSize = 7.0,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = new SolidColorBrush(Color.FromRgb(3, 105, 161)),
                        Margin = new Thickness(0, 2, 0, 0)
                    });
                    geoBorder.Child = geoStack;
                    qrRow.Children.Add(geoBorder);
                }
            }

            if (qrRow.Children.Count > 0)
            {
                Grid.SetColumn(qrRow, 4);
                grid.Children.Add(qrRow);
            }
        }

        return grid;
    }

    private static Border BuildSignatureBlock(PrintSettings settings)
    {
        var sigBorder = new Border
        {
            BorderBrush = new SolidColorBrush(Color.FromRgb(51, 65, 85)),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 5, 8, 5),
            MinHeight = 58
        };
        var sigStack = new StackPanel();
        string engTitle = string.IsNullOrWhiteSpace(settings.EngineerOrCompany) ? "شهرداری بریس" : settings.EngineerOrCompany;
        sigStack.Children.Add(new TextBlock { Text = engTitle, FontSize = 10, FontWeight = FontWeights.Bold });
        if (!string.IsNullOrWhiteSpace(settings.EngineerLicenseNumber))
            sigStack.Children.Add(new TextBlock { Text = $"شماره پروانه / نظام مهندسی: {settings.EngineerLicenseNumber}", FontSize = 8.5, Foreground = Brushes.DimGray });
        if (settings.ShowSignatureBlock)
        {
            var signers = new (string Title, string Name)[]
            {
                (settings.SignatureTitle1 ?? string.Empty, settings.SignatureName1 ?? string.Empty),
                (settings.SignatureTitle2 ?? string.Empty, settings.SignatureName2 ?? string.Empty),
                (settings.SignatureTitle3 ?? string.Empty, settings.SignatureName3 ?? string.Empty)
            }.Where(s => !string.IsNullOrWhiteSpace(s.Title) || !string.IsNullOrWhiteSpace(s.Name)).ToList();

            if (signers.Count > 0)
            {
                var sigGrid = new Grid { Margin = new Thickness(0, 6, 0, 0) };
                for (int i = 0; i < signers.Count; i++)
                {
                    sigGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var colBox = new Border
                    {
                        BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                        BorderThickness = new Thickness(i == 0 ? 0 : 0.7, 0.7, 0, 0),
                        Padding = new Thickness(4, 3, 4, 2)
                    };
                    var sp = new StackPanel();
                    sp.Children.Add(new TextBlock
                    {
                        Text = signers[i].Title.Trim(),
                        FontSize = 8.2,
                        FontWeight = FontWeights.SemiBold,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59))
                    });
                    if (!string.IsNullOrWhiteSpace(signers[i].Name))
                    {
                        sp.Children.Add(new TextBlock
                        {
                            Text = signers[i].Name.Trim(),
                            FontSize = 7.8,
                            Margin = new Thickness(0, 2, 0, 0),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Foreground = new SolidColorBrush(Color.FromRgb(51, 65, 85))
                        });
                    }
                    sp.Children.Add(new TextBlock
                    {
                        Text = "مهر و امضا",
                        FontSize = 7.3,
                        Margin = new Thickness(0, string.IsNullOrWhiteSpace(signers[i].Name) ? 14 : 8, 0, 0),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        Foreground = Brushes.Gray
                    });
                    colBox.Child = sp;
                    Grid.SetColumn(colBox, i);
                    sigGrid.Children.Add(colBox);
                }
                sigStack.Children.Add(sigGrid);
            }
            else
            {
                sigStack.Children.Add(new TextBlock
                {
                    Text = "محل مهر و امضا:",
                    FontSize = 9,
                    Margin = new Thickness(0, 14, 0, 0),
                    Foreground = Brushes.Gray
                });
            }
        }
        sigBorder.Child = sigStack;
        return sigBorder;
    }

    private static UIElement BuildSectionHeader(string title) => new Border
    {
        Background = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
        Padding = new Thickness(6, 3, 6, 3),
        Child = new TextBlock
        {
            Text = title,
            Foreground = Brushes.White,
            FontSize = 9.5,
            FontWeight = FontWeights.Bold
        }
    };

    private static Grid BuildTableGrid(string[] headers)
    {
        var g = new Grid();
        for (int i = 0; i < headers.Length; i++)
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = i == 0 ? GridLength.Auto : new GridLength(1, GridUnitType.Star) });

        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int i = 0; i < headers.Length; i++)
        {
            var cell = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                BorderThickness = new Thickness(0.5),
                Background = new SolidColorBrush(Color.FromRgb(226, 232, 240)),
                Padding = new Thickness(4, 2, 4, 2),
                Child = new TextBlock
                {
                    Text = headers[i],
                    FontSize = 8.5,
                    FontWeight = FontWeights.Bold,
                    HorizontalAlignment = HorizontalAlignment.Center
                }
            };
            Grid.SetRow(cell, 0);
            Grid.SetColumn(cell, i);
            g.Children.Add(cell);
        }
        return g;
    }

    private static void AddTableRow(Grid g, int dataIndex, string[] values)
    {
        int rowIdx = dataIndex + 1;
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var bg = dataIndex % 2 == 1 ? new SolidColorBrush(Color.FromRgb(248, 250, 252)) : Brushes.White;

        for (int i = 0; i < values.Length; i++)
        {
            var cell = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(203, 213, 225)),
                BorderThickness = new Thickness(0.5),
                Background = bg,
                Padding = new Thickness(4, 1.5, 4, 1.5),
                Child = new TextBlock
                {
                    Text = values[i],
                    FontSize = 8.5,
                    FlowDirection = FlowDirection.LeftToRight,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    FontWeight = i == 0 ? FontWeights.Bold : FontWeights.Normal
                }
            };
            Grid.SetRow(cell, rowIdx);
            Grid.SetColumn(cell, i);
            g.Children.Add(cell);
        }
    }

    private static Color ParseColor(string? hex, Color fallback)
    {
        try
        {
            if (!string.IsNullOrWhiteSpace(hex))
                return (Color)ColorConverter.ConvertFromString(hex);
        }
        catch { }
        return fallback;
    }

    private static void DrawNorthArrowShared(DrawingContext dc, Visual visual, Point center, bool lightBg)
    {
        Color primary = lightBg ? Color.FromRgb(15, 23, 42) : Colors.White;
        var pen = new Pen(new SolidColorBrush(primary), 1.3);
        var fillDark = new SolidColorBrush(primary);

        var leftTri = new StreamGeometry();
        using (var ctx = leftTri.Open())
        {
            ctx.BeginFigure(new Point(center.X, center.Y - 16), true, true);
            ctx.LineTo(new Point(center.X - 6, center.Y + 9), true, false);
            ctx.LineTo(new Point(center.X, center.Y + 4), true, false);
        }
        leftTri.Freeze();
        dc.DrawGeometry(fillDark, pen, leftTri);

        var rightTri = new StreamGeometry();
        using (var ctx = rightTri.Open())
        {
            ctx.BeginFigure(new Point(center.X, center.Y - 16), true, true);
            ctx.LineTo(new Point(center.X + 6, center.Y + 9), true, false);
            ctx.LineTo(new Point(center.X, center.Y + 4), true, false);
        }
        rightTri.Freeze();
        dc.DrawGeometry(lightBg ? Brushes.White : new SolidColorBrush(Color.FromRgb(30, 41, 59)), pen, rightTri);

        var ft = MakeSharedText(visual, "N", 9.5, primary, FontWeights.Bold);
        dc.DrawText(ft, new Point(center.X - ft.Width * 0.5, center.Y - 29));
    }

    private static void DrawScaleBarShared(DrawingContext dc, Visual visual, Point origin, double pxPerMeter, bool lightBg)
    {
        double targetMeters = 85.0 / Math.Max(1e-6, pxPerMeter);
        double[] niceSteps = { 1, 2, 5, 10, 20, 25, 50, 100, 200, 500, 1000, 2000, 5000 };
        double barMeters = niceSteps.FirstOrDefault(s => s >= targetMeters);
        if (barMeters <= 0) barMeters = Math.Round(targetMeters);

        double barPx = Math.Clamp(barMeters * pxPerMeter, 28, 140);
        double halfPx = barPx * 0.5;

        if (!lightBg)
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromArgb(185, 15, 23, 42)), null,
                new Rect(origin.X - 6, origin.Y - 20, Math.Max(barPx + 24, 105), 34), 4, 4);
        }

        Color fg = lightBg ? Colors.Black : Colors.White;
        var pen = new Pen(new SolidColorBrush(fg), 0.9);
        dc.DrawRectangle(new SolidColorBrush(fg), pen, new Rect(origin.X, origin.Y - 5, halfPx, 5));
        dc.DrawRectangle(lightBg ? Brushes.White : Brushes.DimGray, pen, new Rect(origin.X + halfPx, origin.Y - 5, halfPx, 5));

        var t0 = MakeSharedText(visual, "0", 8, fg, FontWeights.Normal);
        var tEnd = MakeSharedText(visual, $"{barMeters:0.#} m", 8, fg, FontWeights.SemiBold);
        dc.DrawText(t0, new Point(origin.X - 2, origin.Y - 17));
        dc.DrawText(tEnd, new Point(origin.X + barPx - tEnd.Width * 0.5, origin.Y - 17));

        double paperMetersPerDip = (25.4 / 96.0) / 1000.0;
        double numericScale = Math.Round(1.0 / (pxPerMeter * paperMetersPerDip));
        var tScale = MakeSharedText(visual, $"Scale ≈ 1 : {numericScale:N0}", 8, fg, FontWeights.SemiBold);
        dc.DrawText(tScale, new Point(origin.X, origin.Y + 2));
    }

    private static void DrawPrintLabelShared(DrawingContext dc, Visual visual, Point center, string text, Color bg, Color fg, double fontSize, FontWeight? weight = null)
    {
        var ft = MakeSharedText(visual, text, fontSize, fg, weight ?? FontWeights.SemiBold);
        double px = 4, py = 1.5;
        var rect = new Rect(center.X - ft.Width * 0.5 - px, center.Y - ft.Height * 0.5 - py, ft.Width + px * 2, ft.Height + py * 2);
        dc.DrawRoundedRectangle(new SolidColorBrush(bg), new Pen(new SolidColorBrush(Color.FromArgb(110, 100, 116, 139)), 0.6), rect, 3, 3);
        dc.DrawText(ft, new Point(rect.X + px, rect.Y + py));
    }

    private static Rect PlaceAndDrawDeclutteredPill(
        DrawingContext dc,
        Visual visual,
        Point anchor,
        Vector preferredDir,
        double baseOffset,
        string text,
        Color bg,
        Color fg,
        double fontSize,
        FontWeight weight,
        Rect viewport,
        List<Rect> placed,
        bool drawLeader,
        Color leaderColor)
    {
        var ft = MakeSharedText(visual, text, fontSize, fg, weight);
        double px = Math.Max(2.8, fontSize * 0.42);
        double py = Math.Max(1.2, fontSize * 0.18);
        double rw = ft.Width + px * 2;
        double rh = ft.Height + py * 2;

        if (preferredDir.Length < 1e-4) preferredDir = new Vector(0.7, -0.7);
        preferredDir.Normalize();

        double baseAngle = Math.Atan2(preferredDir.Y, preferredDir.X);
        double[] angleOffsets = { 0, 0.45, -0.45, 0.95, -0.95, 1.55, -1.55, 2.2, -2.2, Math.PI };
        double[] distMultipliers = { 1.0, 1.45, 1.95, 2.55, 3.25 };

        Rect bestRect = Rect.Empty;
        double bestScore = double.MaxValue;
        double pad = 4.0;

        foreach (double dm in distMultipliers)
        {
            double dist = baseOffset * dm;
            foreach (double da in angleOffsets)
            {
                double ang = baseAngle + da;
                double cx = anchor.X + Math.Cos(ang) * (dist + rw * 0.28);
                double cy = anchor.Y + Math.Sin(ang) * (dist + rh * 0.42);

                double rx = Math.Clamp(cx - rw * 0.5, viewport.Left + pad, Math.Max(viewport.Left + pad, viewport.Right - rw - pad));
                double ry = Math.Clamp(cy - rh * 0.5, viewport.Top + pad, Math.Max(viewport.Top + pad, viewport.Bottom - rh - pad));
                var cand = new Rect(rx, ry, rw, rh);

                double overlapPenalty = 0;
                foreach (var ex in placed)
                {
                    var inter = Rect.Intersect(cand, ex);
                    if (!inter.IsEmpty && inter.Width > 0 && inter.Height > 0)
                        overlapPenalty += (inter.Width + 2.0) * (inter.Height + 2.0) * 20.0;
                }

                double dx = (rx + rw * 0.5) - anchor.X;
                double dy = (ry + rh * 0.5) - anchor.Y;
                double distCost = Math.Sqrt(dx * dx + dy * dy) * 0.35 + Math.Abs(da) * 6.0;
                double score = overlapPenalty + distCost;

                if (score < bestScore)
                {
                    bestScore = score;
                    bestRect = cand;
                    if (overlapPenalty <= 0.01 && dm <= 1.05 && Math.Abs(da) <= 0.5)
                        break;
                }
            }
            if (bestScore < 28.0) break;
        }

        if (drawLeader)
        {
            double nearX = Math.Clamp(anchor.X, bestRect.Left, bestRect.Right);
            double nearY = Math.Clamp(anchor.Y, bestRect.Top, bestRect.Bottom);
            double ldx = nearX - anchor.X, ldy = nearY - anchor.Y;
            if (ldx * ldx + ldy * ldy > 36.0)
            {
                var leaderPen = new Pen(new SolidColorBrush(leaderColor), 0.9);
                dc.DrawLine(leaderPen, anchor, new Point(nearX, nearY));
            }
        }

        dc.DrawRoundedRectangle(new SolidColorBrush(bg), new Pen(new SolidColorBrush(Color.FromArgb(145, 148, 163, 184)), 0.7), bestRect, 3, 3);
        dc.DrawText(ft, new Point(bestRect.X + px, bestRect.Y + py));
        placed.Add(new Rect(bestRect.X - 1.5, bestRect.Y - 1.5, bestRect.Width + 3.0, bestRect.Height + 3.0));
        return bestRect;
    }

    private static Vector ComputeOutwardNormal(IReadOnlyList<Point> sPts, int idx, Point centroid, bool isClosed)
    {
        int n = sPts.Count;
        if (n < 2) return new Vector(0.7, -0.7);
        Point cur = sPts[idx];

        if (isClosed && n >= 3)
        {
            var v = new Vector(cur.X - centroid.X, cur.Y - centroid.Y);
            if (v.Length > 1e-3) { v.Normalize(); return v; }
        }

        Point prev = idx > 0 ? sPts[idx - 1] : sPts[idx];
        Point next = idx < n - 1 ? sPts[idx + 1] : sPts[idx];
        var tangent = new Vector(next.X - prev.X, next.Y - prev.Y);
        if (tangent.Length < 1e-3) return new Vector(1, -1);
        tangent.Normalize();
        // عمود بر مسیر (یک در میان چپ و راست برای مسیرهای شلوغ)
        var perp = new Vector(-tangent.Y, tangent.X);
        if (idx % 2 == 1) perp = -perp;
        return perp;
    }

    private static FormattedText MakeSharedText(Visual visual, string text, double size, Color color, FontWeight weight)
    {
        var tf = new Typeface(App.PersianFontFamily, FontStyles.Normal, weight, FontStretches.Normal);
        return new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, tf, size,
            new SolidColorBrush(color), VisualTreeHelper.GetDpi(visual).PixelsPerDip);
    }

    /// <summary>المان برداری نقشه CAD برای چاپ رسمی (تکی و چندمحدوده‌ای)</summary>
    private sealed class PrintCadMapElement : FrameworkElement
    {
        private readonly CadRenderModel? _cad;
        private readonly IReadOnlyList<SurveyFeature> _features;
        private readonly IReadOnlyList<FeatureOverlapInfo> _overlaps;
        private readonly bool _isMultiMode;
        private readonly PrintSettings _settings;
        private readonly bool _persianDigits;
        private readonly IReadOnlyList<CadDimensionItem> _dimensions;
        private readonly IReadOnlyList<MapAnnotationPin> _pins;

        public PrintCadMapElement(
            CadRenderModel? cad,
            IReadOnlyList<SurveyFeature> features,
            IReadOnlyList<FeatureOverlapInfo> overlaps,
            bool isMultiMode,
            PrintSettings settings,
            bool persianDigits,
            IReadOnlyList<CadDimensionItem>? dimensions = null,
            IReadOnlyList<MapAnnotationPin>? pins = null)
        {
            FlowDirection = FlowDirection.LeftToRight;
            _cad = cad;
            _features = features;
            _overlaps = overlaps;
            _isMultiMode = isMultiMode;
            _settings = settings;
            _persianDigits = persianDigits;
            _dimensions = dimensions ?? Array.Empty<CadDimensionItem>();
            _pins = pins ?? Array.Empty<MapAnnotationPin>();
            ClipToBounds = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            if (w <= 10 || h <= 10) return;

            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, w, h));

            var allPts = _features.SelectMany(f => f.Points).ToList();
            double minX = double.PositiveInfinity, minY = double.PositiveInfinity;
            double maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;

            if (_settings.HasCustomPlotBounds)
            {
                minX = _settings.PlotMinX;
                minY = _settings.PlotMinY;
                maxX = _settings.PlotMaxX;
                maxY = _settings.PlotMaxY;
            }
            else if (allPts.Count > 0)
            {
                minX = allPts.Min(p => p.Easting);
                minY = allPts.Min(p => p.Northing);
                maxX = allPts.Max(p => p.Easting);
                maxY = allPts.Max(p => p.Northing);

                if (allPts.Count == 1 || (maxX - minX < 1e-6 && maxY - minY < 1e-6))
                {
                    minX -= 45.0; maxX += 45.0;
                    minY -= 45.0; maxY += 45.0;
                }
                else
                {
                    double dx = Math.Max(20.0, maxX - minX);
                    double dy = Math.Max(20.0, maxY - minY);
                    minX -= dx * 0.25; maxX += dx * 0.25;
                    minY -= dy * 0.25; maxY += dy * 0.25;
                }
            }
            else if (_cad != null && _cad.HasGeometry)
            {
                minX = _cad.MinX; minY = _cad.MinY;
                maxX = _cad.MaxX; maxY = _cad.MaxY;
            }
            else
            {
                var emptyFt = MakeSharedText(this, "فایل CAD انتخاب نشده است", 11, Colors.Gray, FontWeights.Normal);
                dc.DrawText(emptyFt, new Point((w - emptyFt.Width) * 0.5, (h - emptyFt.Height) * 0.5));
                return;
            }

            double cx = (minX + maxX) * 0.5;
            double cy = (minY + maxY) * 0.5;
            double zoomOut = Math.Clamp(_settings.PrintZoomOutFactor <= 0 ? 1.0 : _settings.PrintZoomOutFactor, 0.5, 6.0);
            double scale = Math.Min((w * 0.86) / Math.Max(1.0, maxX - minX), (h * 0.80) / Math.Max(1.0, maxY - minY)) / zoomOut;
            Point W2S(double wx, double wy) => new((wx - cx) * scale + w * 0.5, -(wy - cy) * scale + h * 0.48);

            if (_settings.IncludeDwgUnderlay && _cad != null)
            {
                var visibleLayers = _cad.Layers.Where(l => l.IsVisible).Select(l => l.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
                var grayPen = new Pen(new SolidColorBrush(Color.FromRgb(185, 195, 208)), 0.65);
                grayPen.Freeze();

                double vHalfW = (w * 0.55) / scale;
                double vHalfH = (h * 0.55) / scale;
                double vMinX = cx - vHalfW, vMaxX = cx + vHalfW;
                double vMinY = cy - vHalfH, vMaxY = cy + vHalfH;

                // تابع کمکی تطبیق رنگ DWG با پس‌زمینه روشن چاپ (یکسان با موتور رندر بوم اصلی)
                Color ResolvePrintCadColor(RgbColor rgb, bool isDefaultWhite)
                {
                    if (_settings.GrayscaleDwgUnderlay)
                        return Color.FromRgb(100, 116, 139);
                    if (isDefaultWhite || (rgb.R > 240 && rgb.G > 240 && rgb.B > 240))
                        return Color.FromRgb(30, 41, 59);
                    return Color.FromRgb(rgb.R, rgb.G, rgb.B);
                }

                var hatchBrushCache = new Dictionary<ulong, Brush>();
                Brush GetPrintHatchBrush(RgbColor rgb, bool isDefaultWhite, bool isSolid)
                {
                    Color c = ResolvePrintCadColor(rgb, isDefaultWhite);
                    ulong key = ((ulong)(isSolid ? 1 : 0) << 24) | ((uint)c.R << 16) | ((uint)c.G << 8) | c.B;
                    if (!hatchBrushCache.TryGetValue(key, out var brush))
                    {
                        if (isSolid)
                        {
                            byte alpha = _settings.GrayscaleDwgUnderlay ? (byte)55 : (byte)220;
                            brush = new SolidColorBrush(Color.FromArgb(alpha, c.R, c.G, c.B));
                        }
                        else
                        {
                            // هاشور خطی مورب (مطابق CadCanvasControl برای لایه‌های Hatch Ayani و هاشورهای رنگی)
                            var dg = new DrawingGroup();
                            byte bgA = _settings.GrayscaleDwgUnderlay ? (byte)25 : (byte)95;
                            byte lnA = _settings.GrayscaleDwgUnderlay ? (byte)110 : (byte)215;
                            dg.Children.Add(new GeometryDrawing(new SolidColorBrush(Color.FromArgb(bgA, c.R, c.G, c.B)), null, new RectangleGeometry(new Rect(0, 0, 8, 8))));
                            dg.Children.Add(new GeometryDrawing(null, new Pen(new SolidColorBrush(Color.FromArgb(lnA, c.R, c.G, c.B)), 0.95), new LineGeometry(new Point(0, 8), new Point(8, 0))));
                            dg.Freeze();
                            brush = new DrawingBrush(dg) { TileMode = TileMode.Tile, Viewport = new Rect(0, 0, 8, 8), ViewportUnits = BrushMappingMode.Absolute };
                        }
                        brush.Freeze();
                        hatchBrushCache[key] = brush;
                    }
                    return brush;
                }

                // ۱. رسم هاشورها (پر و خطی)
                var hIndices = _cad.SpatialGrid?.QueryHatches(vMinX, vMinY, vMaxX, vMaxY);
                int hCount = hIndices?.Count ?? _cad.Hatches.Count;
                for (int hi = 0; hi < hCount; hi++)
                {
                    var hatch = _cad.Hatches[hIndices != null ? hIndices[hi] : hi];
                    if (!visibleLayers.Contains(hatch.LayerName) || hatch.Loops.Count == 0) continue;
                    if (hatch.MaxX < vMinX || hatch.MinX > vMaxX || hatch.MaxY < vMinY || hatch.MinY > vMaxY) continue;

                    var geo = new StreamGeometry { FillRule = FillRule.EvenOdd };
                    bool hasLoop = false;
                    using (var ctx = geo.Open())
                    {
                        foreach (var loop in hatch.Loops)
                        {
                            if (loop.Count < 3) continue;
                            var sPts = loop.Select(p => W2S(p.X, p.Y)).ToArray();
                            ctx.BeginFigure(sPts[0], true, true);
                            ctx.PolyLineTo(sPts.Skip(1).ToArray(), false, false);
                            hasLoop = true;
                        }
                    }
                    if (!hasLoop) continue;
                    geo.Freeze();
                    dc.DrawGeometry(GetPrintHatchBrush(hatch.Color, hatch.IsDefaultWhite, hatch.IsSolid), null, geo);
                }

                // ۲. رسم پلی‌لاین‌ها در دو پاس: اول پلی‌لاین‌های توپر (مثل حرف P پارکینگ) و سپس خطوط و نوارهای ضخیم (ConstantWidth)
                var pIndices = _cad.SpatialGrid?.QueryPolylines(vMinX, vMinY, vMaxX, vMaxY);
                int pCount = pIndices?.Count ?? _cad.Polylines.Count;
                for (int pass = 0; pass < 2; pass++)
                {
                    bool drawFilledPass = (pass == 0);
                    for (int pi = 0; pi < pCount; pi++)
                    {
                        var poly = _cad.Polylines[pIndices != null ? pIndices[pi] : pi];
                        if (poly.IsFilled != drawFilledPass) continue;
                        if (poly.Points.Count < 2 || !visibleLayers.Contains(poly.LayerName)) continue;
                        if (poly.MaxX < vMinX || poly.MinX > vMaxX || poly.MaxY < vMinY || poly.MinY > vMaxY) continue;

                        var pts = poly.Points.Select(p => W2S(p.X, p.Y)).ToArray();
                        var geo = new StreamGeometry();
                        using (var ctx = geo.Open())
                        {
                            ctx.BeginFigure(pts[0], isFilled: poly.IsFilled, isClosed: poly.IsClosed || poly.IsFilled);
                            ctx.PolyLineTo(pts.Skip(1).ToArray(), !poly.IsFilled, false);
                        }
                        geo.Freeze();

                        if (poly.IsFilled)
                        {
                            dc.DrawGeometry(GetPrintHatchBrush(poly.Color, poly.IsDefaultWhite, isSolid: true), null, geo);
                        }
                        else if (poly.WorldWidth > 0)
                        {
                            double pxWidth = Math.Clamp(poly.WorldWidth * scale, 1.0, 80.0);
                            Color wc = ResolvePrintCadColor(poly.Color, poly.IsDefaultWhite);
                            var widePen = new Pen(new SolidColorBrush(Color.FromArgb(225, wc.R, wc.G, wc.B)), pxWidth)
                            {
                                StartLineCap = PenLineCap.Round,
                                EndLineCap = PenLineCap.Round,
                                LineJoin = PenLineJoin.Round
                            };
                            widePen.Freeze();
                            dc.DrawGeometry(null, widePen, geo);
                        }
                        else
                        {
                            Color pc = ResolvePrintCadColor(poly.Color, poly.IsDefaultWhite);
                            Pen pen;
                            if (_settings.GrayscaleDwgUnderlay && poly.LinePattern == CadLinePattern.Solid)
                            {
                                pen = grayPen;
                            }
                            else
                            {
                                pen = new Pen(new SolidColorBrush(pc), 0.75);
                                if (poly.LinePattern == CadLinePattern.Dashed) pen.DashStyle = new DashStyle(new[] { 6.0, 4.0 }, 0);
                                else if (poly.LinePattern == CadLinePattern.DashDot) pen.DashStyle = new DashStyle(new[] { 7.0, 3.0, 1.5, 3.0 }, 0);
                                else if (poly.LinePattern == CadLinePattern.Dotted) pen.DashStyle = new DashStyle(new[] { 1.5, 3.0 }, 0);
                                pen.Freeze();
                            }
                            dc.DrawGeometry(null, pen, geo);
                        }
                    }
                }

                // ۳. رسم دایره‌ها (Circles)
                for (int ci = 0; ci < _cad.Circles.Count; ci++)
                {
                    var circle = _cad.Circles[ci];
                    if (!visibleLayers.Contains(circle.LayerName)) continue;
                    if (circle.CenterX + circle.Radius < vMinX || circle.CenterX - circle.Radius > vMaxX ||
                        circle.CenterY + circle.Radius < vMinY || circle.CenterY - circle.Radius > vMaxY) continue;
                    double r = circle.Radius * scale;
                    if (r < 0.6) continue;
                    Color cc = ResolvePrintCadColor(circle.Color, circle.IsDefaultWhite);
                    var cPen = _settings.GrayscaleDwgUnderlay ? grayPen : new Pen(new SolidColorBrush(cc), 0.75);
                    if (!cPen.IsFrozen) cPen.Freeze();
                    dc.DrawEllipse(null, cPen, W2S(circle.CenterX, circle.CenterY), r, r);
                }

                // ۴. رسم متون DWG (از جمله متراژ معابر مانند ST24:m، ST14:m، ST12:m با چرخش و ترازبندی دقیق)
                double dpiScale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
                var cadTypeface = new Typeface(new FontFamily("Vazirmatn, Tahoma"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
                for (int ti = 0; ti < _cad.Texts.Count; ti++)
                {
                    var txt = _cad.Texts[ti];
                    if (!visibleLayers.Contains(txt.LayerName) || string.IsNullOrWhiteSpace(txt.CleanedText)) continue;
                    double pxHeight = txt.Height * scale;
                    if (pxHeight < 3.2) continue;
                    if (txt.X < vMinX || txt.X > vMaxX || txt.Y < vMinY || txt.Y > vMaxY) continue;

                    Point tp = W2S(txt.X, txt.Y);
                    Color tc = ResolvePrintCadColor(txt.Color, txt.IsDefaultWhite);
                    var ft = new FormattedText(
                        txt.CleanedText,
                        CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight,
                        cadTypeface,
                        Math.Clamp(pxHeight, 5.5, 48.0),
                        new SolidColorBrush(tc),
                        dpiScale);

                    double drawX = txt.HorizontalAlign switch
                    {
                        CadTextAlign.Right => tp.X - ft.Width,
                        CadTextAlign.Center => tp.X - ft.Width * 0.5,
                        _ => tp.X
                    };

                    if (Math.Abs(txt.RotationDegrees) > 0.5)
                    {
                        dc.PushTransform(new RotateTransform(-txt.RotationDegrees, tp.X, tp.Y));
                        dc.DrawText(ft, new Point(drawX, tp.Y - ft.Height));
                        dc.Pop();
                    }
                    else
                    {
                        dc.DrawText(ft, new Point(drawX, tp.Y - ft.Height));
                    }
                }
            }

            // رسم تمام محدوده‌های انتخاب‌شده برای چاپ
            foreach (var feat in _features)
            {
                if (feat.Points.Count == 0) continue;
                Color fColor = _isMultiMode
                    ? ParseColor(feat.ColorHex, Color.FromRgb(185, 28, 28))
                    : Color.FromRgb(185, 28, 28);

                if (_settings.ShowOffsetBuffers && feat.OffsetPolygon.Count >= 3)
                {
                    var offPts = feat.OffsetPolygon.Select(p => W2S(p.X, p.Y)).ToList();
                    var offGeo = new StreamGeometry();
                    using (var ctx = offGeo.Open())
                    {
                        ctx.BeginFigure(offPts[0], true, true);
                        ctx.PolyLineTo(offPts.Skip(1).ToList(), true, true);
                    }
                    offGeo.Freeze();
                    var offPen = new Pen(new SolidColorBrush(Color.FromRgb(234, 88, 12)), 1.3) { DashStyle = DashStyles.Dash };
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(25, 234, 88, 12)), offPen, offGeo);
                }

                var sPts = feat.Points.Select(p => W2S(p.Easting, p.Northing)).ToList();
                if (sPts.Count >= 2)
                {
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(sPts[0], feat.Metrics.IsPolygonClosed, feat.Metrics.IsPolygonClosed);
                        ctx.PolyLineTo(sPts.Skip(1).ToList(), true, true);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(
                        feat.Metrics.IsPolygonClosed ? new SolidColorBrush(Color.FromArgb(42, fColor.R, fColor.G, fColor.B)) : null,
                        new Pen(new SolidColorBrush(fColor), 2.0), geo);
                }

                var placedLabels = new List<Rect>();
                var mapViewport = new Rect(6, 26, Math.Max(40, w - 12), Math.Max(40, h - 54));
                double lblScale = Math.Clamp(_settings.PrintLabelScale <= 0 ? 0.85 : _settings.PrintLabelScale, 0.55, 1.30);
                double lblOffset = Math.Clamp(_settings.PrintLabelOffsetPx <= 0 ? 15.0 : _settings.PrintLabelOffsetPx, 6.0, 28.0);
                Point featCenter = feat.Points.Count >= 2 ? W2S(feat.Metrics.CentroidX, feat.Metrics.CentroidY) : new Point(w * 0.5, h * 0.5);

                if (feat.Points.Count >= 2)
                {
                    string valText = feat.Metrics.IsPolygonClosed
                        ? $"{PersianTextHelper.FormatNumber(_settings.UseGroundArea ? feat.Metrics.GroundAreaSqMeters : feat.Metrics.PlanarAreaSqMeters, 2, _persianDigits)} m²"
                        : $"{PersianTextHelper.FormatNumber(_settings.UseGroundArea ? feat.Metrics.GroundPerimeterMeters : feat.Metrics.PlanarPerimeterMeters, 2, _persianDigits)} m";
                    string label = _settings.ShowFeatureOwnerNames && !string.IsNullOrWhiteSpace(feat.Name)
                        ? $"{feat.Name} ({valText})"
                        : (feat.Metrics.IsPolygonClosed ? $"S = {valText}" : $"L = {valText}");

                    Color bgCol = _isMultiMode ? Color.FromArgb(230, (byte)(fColor.R * 0.5), (byte)(fColor.G * 0.5), (byte)(fColor.B * 0.5)) : Color.FromArgb(235, 30, 58, 95);
                    var cRect = PlaceAndDrawDeclutteredPill(dc, this, featCenter, new Vector(0, 0), 0, label, bgCol, Colors.White, 8.8 * lblScale, FontWeights.Bold, mapViewport, placedLabels, false, Colors.Transparent);
                }

                for (int i = 0; i < feat.Points.Count; i++)
                {
                    Point sp = sPts[i];
                    dc.DrawEllipse(new SolidColorBrush(fColor), new Pen(Brushes.White, 1.2), sp, _isMultiMode ? 3.0 : 3.5, _isMultiMode ? 3.0 : 3.5);
                    if (!_isMultiMode && (_settings.ShowVertexLabelsOnMap || _settings.ShowUtmCoordsOnMap))
                    {
                        var dir = ComputeOutwardNormal(sPts, i, featCenter, feat.Metrics.IsPolygonClosed);
                        if (_settings.ShowUtmCoordsOnMap)
                        {
                            string xStr = PersianTextHelper.FormatNumber(feat.Points[i].Easting, 2, _persianDigits);
                            string yStr = PersianTextHelper.FormatNumber(feat.Points[i].Northing, 2, _persianDigits);
                            string utmTxt = _settings.ShowVertexLabelsOnMap
                                ? $"{feat.Points[i].Label} | {xStr} , {yStr}"
                                : $"{xStr} , {yStr}";
                            PlaceAndDrawDeclutteredPill(dc, this, sp, dir, lblOffset + 8.0, utmTxt,
                                Color.FromArgb(242, 15, 23, 42), Colors.White, 7.1 * lblScale, FontWeights.SemiBold,
                                mapViewport, placedLabels, true, Color.FromArgb(190, 51, 65, 85));
                        }
                        else if (_settings.ShowVertexLabelsOnMap)
                        {
                            PlaceAndDrawDeclutteredPill(dc, this, sp, dir, lblOffset, feat.Points[i].Label,
                                Color.FromArgb(240, 15, 23, 42), Colors.White, 8.5 * lblScale, FontWeights.Bold,
                                mapViewport, placedLabels, true, Color.FromArgb(170, 71, 85, 105));
                        }
                    }
                }

                if (!_isMultiMode && _settings.ShowEdgeDistances)
                {
                    for (int ei = 0; ei < feat.Metrics.Edges.Count; ei++)
                    {
                        var edge = feat.Metrics.Edges[ei];
                        Point mp = W2S(edge.MidX, edge.MidY);
                        double len = _settings.UseGroundArea ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                        var pA = ei < sPts.Count ? sPts[ei] : mp;
                        var pB = (ei + 1) < sPts.Count ? sPts[ei + 1] : (sPts.Count > 0 ? sPts[0] : mp);
                        var eVec = new Vector(pB.X - pA.X, pB.Y - pA.Y);
                        Vector eNorm = eVec.Length > 1e-3 ? new Vector(-eVec.Y / eVec.Length, eVec.X / eVec.Length) : new Vector(0, -1);
                        if (feat.Metrics.IsPolygonClosed && (eNorm.X * (mp.X - featCenter.X) + eNorm.Y * (mp.Y - featCenter.Y)) < 0)
                            eNorm = -eNorm;
                        else if (!feat.Metrics.IsPolygonClosed && ei % 2 == 0)
                            eNorm = -eNorm;

                        PlaceAndDrawDeclutteredPill(dc, this, mp, eNorm, Math.Max(8.0, lblOffset * 0.72),
                            $"{PersianTextHelper.FormatNumber(len, 2, _persianDigits)} m",
                            Color.FromArgb(232, 255, 255, 255), Color.FromRgb(15, 23, 42), 7.8 * lblScale, FontWeights.SemiBold,
                            mapViewport, placedLabels, true, Color.FromArgb(140, 100, 116, 139));
                    }
                }
            }

            // تداخل املاک
            foreach (var ov in _overlaps)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    foreach (var poly in ov.OverlapPolygons)
                    {
                        if (poly.Count < 3) continue;
                        var pts = poly.Select(p => W2S(p.X, p.Y)).ToList();
                        ctx.BeginFigure(pts[0], true, true);
                        ctx.PolyLineTo(pts.Skip(1).ToList(), true, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(95, 220, 38, 38)), null, geo);
            }

            if (_settings.ShowDimensions && _dimensions.Count > 0)
            {
                foreach (var d in _dimensions)
                {
                    double dx = d.X2 - d.X1, dy = d.Y2 - d.Y1;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 1e-6) continue;
                    double nx = -dy / dist, ny = dx / dist;
                    Point sp1 = W2S(d.X1, d.Y1), sp2 = W2S(d.X2, d.Y2);
                    Point so1 = W2S(d.X1 + nx * d.OffsetDistance, d.Y1 + ny * d.OffsetDistance);
                    Point so2 = W2S(d.X2 + nx * d.OffsetDistance, d.Y2 + ny * d.OffsetDistance);
                    var dcPen = new Pen(new SolidColorBrush(Color.FromRgb(21, 128, 61)), 1.3);
                    var extPen = new Pen(new SolidColorBrush(Color.FromRgb(100, 116, 139)), 0.8) { DashStyle = DashStyles.Dot };
                    dc.DrawLine(extPen, sp1, so1);
                    dc.DrawLine(extPen, sp2, so2);
                    dc.DrawLine(dcPen, so1, so2);
                    dc.DrawEllipse(Brushes.ForestGreen, null, so1, 2.2, 2.2);
                    dc.DrawEllipse(Brushes.ForestGreen, null, so2, 2.2, 2.2);
                    DrawPrintLabelShared(dc, this, new Point((so1.X + so2.X) * 0.5, (so1.Y + so2.Y) * 0.5),
                        $"{PersianTextHelper.FormatNumber(dist, 2, _persianDigits)} m",
                        Color.FromArgb(235, 255, 255, 255), Color.FromRgb(21, 128, 61), 8.2, FontWeights.Bold);
                }
            }

            if (_settings.ShowPins && _pins.Count > 0)
            {
                foreach (var pin in _pins)
                {
                    Point sp = W2S(pin.Easting, pin.Northing);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(217, 119, 6)), new Pen(Brushes.White, 1.0), sp, 3.6, 3.6);
                    DrawPrintLabelShared(dc, this, new Point(sp.X, sp.Y - 12), pin.Title,
                        Color.FromArgb(230, 30, 41, 59), Colors.White, 8.0, FontWeights.SemiBold);
                }
            }

            DrawNorthArrowShared(dc, this, new Point(28, 38), lightBg: true);
            DrawScaleBarShared(dc, this, new Point(18, h - 20), scale, lightBg: true);
        }
    }

    /// <summary>المان نقشه ماهواره‌ای زمین برای چاپ رسمی (تکی و چندمحدوده‌ای)</summary>
    private sealed class PrintSatelliteMapElement : FrameworkElement
    {
        private readonly IReadOnlyList<SurveyFeature> _features;
        private readonly IReadOnlyList<FeatureOverlapInfo> _overlaps;
        private readonly bool _isMultiMode;
        private readonly PrintSettings _settings;
        private readonly bool _persianDigits;
        private readonly int _zone;
        private readonly bool _isNorthern;
        private readonly double _fallbackLat;
        private readonly double _fallbackLon;
        private readonly IReadOnlyList<CadDimensionItem> _dimensions;
        private readonly IReadOnlyList<MapAnnotationPin> _pins;

        public PrintSatelliteMapElement(
            IReadOnlyList<SurveyFeature> features,
            IReadOnlyList<FeatureOverlapInfo> overlaps,
            bool isMultiMode,
            PrintSettings settings,
            bool persianDigits,
            int zone,
            bool isNorthern,
            double fallbackLat,
            double fallbackLon,
            IReadOnlyList<CadDimensionItem>? dimensions = null,
            IReadOnlyList<MapAnnotationPin>? pins = null)
        {
            FlowDirection = FlowDirection.LeftToRight;
            _features = features;
            _overlaps = overlaps;
            _isMultiMode = isMultiMode;
            _settings = settings;
            _persianDigits = persianDigits;
            _zone = zone;
            _isNorthern = isNorthern;
            _fallbackLat = fallbackLat;
            _fallbackLon = fallbackLon;
            _dimensions = dimensions ?? Array.Empty<CadDimensionItem>();
            _pins = pins ?? Array.Empty<MapAnnotationPin>();
            ClipToBounds = true;
        }

        protected override void OnRender(DrawingContext dc)
        {
            base.OnRender(dc);
            double w = ActualWidth, h = ActualHeight;
            if (w <= 10 || h <= 10) return;

            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(15, 23, 42)), null, new Rect(0, 0, w, h));

            var allPts = _features.SelectMany(f => f.Points).ToList();
            double cLat = _fallbackLat, cLon = _fallbackLon, zoom = 16.5;
            if (_settings.HasCustomPlotBounds)
            {
                var (lat1, lon1) = CoordinateConverter.UtmToLatLon(_settings.PlotMinX, _settings.PlotMinY, _zone, _isNorthern);
                var (lat2, lon2) = CoordinateConverter.UtmToLatLon(_settings.PlotMaxX, _settings.PlotMaxY, _zone, _isNorthern);
                cLat = (lat1 + lat2) * 0.5;
                cLon = (lon1 + lon2) * 0.5;
                double latSpanM = Math.Max(20.0, Math.Abs(lat2 - lat1) * 111320.0);
                double lonSpanM = Math.Max(20.0, Math.Abs(lon2 - lon1) * 111320.0 * Math.Cos(cLat * Math.PI / 180.0));
                double zoomOut = Math.Clamp(_settings.PrintZoomOutFactor <= 0 ? 1.0 : _settings.PrintZoomOutFactor, 0.5, 6.0);
                double mpp = Math.Max(lonSpanM / (w * 0.85), latSpanM / (h * 0.85)) * zoomOut;
                zoom = SatelliteTileService.ZoomFromMetersPerPixel(cLat, mpp);
            }
            else if (allPts.Count > 0)
            {
                double minLat = allPts.Min(p => p.Latitude);
                double maxLat = allPts.Max(p => p.Latitude);
                double minLon = allPts.Min(p => p.Longitude);
                double maxLon = allPts.Max(p => p.Longitude);
                cLat = (minLat + maxLat) * 0.5;
                cLon = (minLon + maxLon) * 0.5;

                double latSpanM = Math.Max(35.0, (maxLat - minLat) * 111320.0);
                double lonSpanM = Math.Max(35.0, (maxLon - minLon) * 111320.0 * Math.Cos(cLat * Math.PI / 180.0));
                double zoomOut = Math.Clamp(_settings.PrintZoomOutFactor <= 0 ? 1.0 : _settings.PrintZoomOutFactor, 0.5, 6.0);
                double mpp = Math.Max(lonSpanM / (w * 0.72), latSpanM / (h * 0.72)) * zoomOut;
                zoom = SatelliteTileService.ZoomFromMetersPerPixel(cLat, mpp);
            }

            int maxZ = SatelliteTileService.GetMaxZoom(_settings.SatelliteProvider);
            int tileZ = Math.Clamp((int)Math.Floor(zoom), 2, maxZ);
            double zoomScale = Math.Pow(2.0, zoom - tileZ);
            double tileScreenSize = 256.0 * zoomScale;

            var (cpx, cpy) = SatelliteTileService.LatLonToWorldPixels(cLat, cLon, tileZ);
            int minTx = (int)Math.Floor((cpx - (w * 0.5) / zoomScale) / 256.0);
            int maxTx = (int)Math.Floor((cpx + (w * 0.5) / zoomScale) / 256.0);
            int minTy = (int)Math.Floor((cpy - (h * 0.5) / zoomScale) / 256.0);
            int maxTy = (int)Math.Floor((cpy + (h * 0.5) / zoomScale) / 256.0);
            int maxIdx = 1 << tileZ;

            for (int tx = minTx; tx <= maxTx; tx++)
            {
                for (int ty = minTy; ty <= maxTy; ty++)
                {
                    if (ty < 0 || ty >= maxIdx) continue;
                    int wx = ((tx % maxIdx) + maxIdx) % maxIdx;
                    double sx = w * 0.5 + (tx * 256.0 - cpx) * zoomScale;
                    double sy = h * 0.5 + (ty * 256.0 - cpy) * zoomScale;
                    var rect = new Rect(Math.Floor(sx), Math.Floor(sy), Math.Ceiling(tileScreenSize) + 0.8, Math.Ceiling(tileScreenSize) + 0.8);

                    var bmp = SatelliteTileService.GetTileForPrint(_settings.SatelliteProvider, tileZ, wx, ty);
                    if (bmp != null)
                        dc.DrawImage(bmp, rect);
                }
            }

            Point G2S(double lat, double lon)
            {
                var (px, py) = SatelliteTileService.LatLonToWorldPixels(lat, lon, tileZ);
                return new Point(w * 0.5 + (px - cpx) * zoomScale, h * 0.5 + (py - cpy) * zoomScale);
            }

            foreach (var feat in _features)
            {
                if (feat.Points.Count == 0) continue;
                Color fColor = _isMultiMode
                    ? ParseColor(feat.ColorHex, Color.FromRgb(250, 204, 21))
                    : Color.FromRgb(250, 204, 21);

                if (_settings.ShowOffsetBuffers && feat.OffsetPolygon.Count >= 3)
                {
                    var offPts = feat.OffsetPolygon.Select(wp =>
                    {
                        var g = CoordinateConverter.UtmToLatLon(wp.X, wp.Y, _zone, _isNorthern);
                        return G2S(g.Latitude, g.Longitude);
                    }).ToList();
                    var offGeo = new StreamGeometry();
                    using (var ctx = offGeo.Open())
                    {
                        ctx.BeginFigure(offPts[0], true, true);
                        ctx.PolyLineTo(offPts.Skip(1).ToList(), true, true);
                    }
                    offGeo.Freeze();
                    var offPen = new Pen(new SolidColorBrush(Color.FromRgb(251, 146, 60)), 1.4) { DashStyle = DashStyles.Dash };
                    dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(30, 251, 146, 60)), offPen, offGeo);
                }

                var sPts = feat.Points.Select(p => G2S(p.Latitude, p.Longitude)).ToList();
                if (sPts.Count >= 2)
                {
                    var geo = new StreamGeometry();
                    using (var ctx = geo.Open())
                    {
                        ctx.BeginFigure(sPts[0], feat.Metrics.IsPolygonClosed, feat.Metrics.IsPolygonClosed);
                        ctx.PolyLineTo(sPts.Skip(1).ToList(), true, true);
                    }
                    geo.Freeze();
                    dc.DrawGeometry(
                        feat.Metrics.IsPolygonClosed ? new SolidColorBrush(Color.FromArgb(55, fColor.R, fColor.G, fColor.B)) : null,
                        new Pen(new SolidColorBrush(fColor), 2.2), geo);
                }

                var placedSatLabels = new List<Rect>();
                var satViewport = new Rect(6, 26, Math.Max(40, w - 12), Math.Max(40, h - 54));
                double lblScale = Math.Clamp(_settings.PrintLabelScale <= 0 ? 0.85 : _settings.PrintLabelScale, 0.55, 1.30);
                double lblOffset = Math.Clamp(_settings.PrintLabelOffsetPx <= 0 ? 15.0 : _settings.PrintLabelOffsetPx, 6.0, 28.0);
                Point satCenter = new Point(w * 0.5, h * 0.5);
                if (feat.Points.Count >= 2)
                {
                    var cg = CoordinateConverter.UtmToLatLon(feat.Metrics.CentroidX, feat.Metrics.CentroidY, _zone, _isNorthern);
                    satCenter = G2S(cg.Latitude, cg.Longitude);
                    string valText = feat.Metrics.IsPolygonClosed
                        ? $"{PersianTextHelper.FormatNumber(_settings.UseGroundArea ? feat.Metrics.GroundAreaSqMeters : feat.Metrics.PlanarAreaSqMeters, 2, _persianDigits)} m²"
                        : $"{PersianTextHelper.FormatNumber(_settings.UseGroundArea ? feat.Metrics.GroundPerimeterMeters : feat.Metrics.PlanarPerimeterMeters, 2, _persianDigits)} m";
                    string label = _settings.ShowFeatureOwnerNames && !string.IsNullOrWhiteSpace(feat.Name)
                        ? $"{feat.Name} ({valText})"
                        : (feat.Metrics.IsPolygonClosed ? $"S = {valText}" : $"L = {valText}");

                    Color bgCol = _isMultiMode ? Color.FromArgb(225, (byte)(fColor.R * 0.45), (byte)(fColor.G * 0.45), (byte)(fColor.B * 0.45)) : Color.FromArgb(228, 2, 132, 199);
                    PlaceAndDrawDeclutteredPill(dc, this, satCenter, new Vector(0, 0), 0, label, bgCol, Colors.White, 8.8 * lblScale, FontWeights.Bold, satViewport, placedSatLabels, false, Colors.Transparent);
                }

                for (int i = 0; i < feat.Points.Count; i++)
                {
                    Point sp = sPts[i];
                    dc.DrawEllipse(new SolidColorBrush(_isMultiMode ? fColor : Color.FromRgb(239, 68, 68)), new Pen(Brushes.White, 1.3), sp, _isMultiMode ? 3.0 : 3.5, _isMultiMode ? 3.0 : 3.5);
                    if (!_isMultiMode && (_settings.ShowVertexLabelsOnMap || _settings.ShowUtmCoordsOnMap))
                    {
                        var dir = ComputeOutwardNormal(sPts, i, satCenter, feat.Metrics.IsPolygonClosed);
                        if (_settings.ShowUtmCoordsOnMap)
                        {
                            string xStr = PersianTextHelper.FormatNumber(feat.Points[i].Easting, 2, _persianDigits);
                            string yStr = PersianTextHelper.FormatNumber(feat.Points[i].Northing, 2, _persianDigits);
                            string utmTxt = _settings.ShowVertexLabelsOnMap
                                ? $"{feat.Points[i].Label} | {xStr} , {yStr}"
                                : $"{xStr} , {yStr}";
                            PlaceAndDrawDeclutteredPill(dc, this, sp, dir, lblOffset + 8.0, utmTxt,
                                Color.FromArgb(230, 15, 23, 42), Colors.White, 7.1 * lblScale, FontWeights.SemiBold,
                                satViewport, placedSatLabels, true, Color.FromArgb(210, 248, 250, 252));
                        }
                        else if (_settings.ShowVertexLabelsOnMap)
                        {
                            PlaceAndDrawDeclutteredPill(dc, this, sp, dir, lblOffset, feat.Points[i].Label,
                                Color.FromArgb(230, 15, 23, 42), Colors.White, 8.5 * lblScale, FontWeights.Bold,
                                satViewport, placedSatLabels, true, Color.FromArgb(200, 248, 250, 252));
                        }
                    }
                }

                if (!_isMultiMode && _settings.ShowEdgeDistances)
                {
                    for (int ei = 0; ei < feat.Metrics.Edges.Count; ei++)
                    {
                        var edge = feat.Metrics.Edges[ei];
                        var mg = CoordinateConverter.UtmToLatLon(edge.MidX, edge.MidY, _zone, _isNorthern);
                        Point mp = G2S(mg.Latitude, mg.Longitude);
                        double len = _settings.UseGroundArea ? edge.GroundLengthMeters : edge.PlanarLengthMeters;
                        var pA = ei < sPts.Count ? sPts[ei] : mp;
                        var pB = (ei + 1) < sPts.Count ? sPts[ei + 1] : (sPts.Count > 0 ? sPts[0] : mp);
                        var eVec = new Vector(pB.X - pA.X, pB.Y - pA.Y);
                        Vector eNorm = eVec.Length > 1e-3 ? new Vector(-eVec.Y / eVec.Length, eVec.X / eVec.Length) : new Vector(0, -1);
                        if (feat.Metrics.IsPolygonClosed && (eNorm.X * (mp.X - satCenter.X) + eNorm.Y * (mp.Y - satCenter.Y)) < 0)
                            eNorm = -eNorm;
                        else if (!feat.Metrics.IsPolygonClosed && ei % 2 == 0)
                            eNorm = -eNorm;

                        PlaceAndDrawDeclutteredPill(dc, this, mp, eNorm, Math.Max(8.0, lblOffset * 0.72),
                            $"{PersianTextHelper.FormatNumber(len, 2, _persianDigits)} m",
                            Color.FromArgb(222, 15, 23, 42), Color.FromRgb(250, 204, 21), 7.8 * lblScale, FontWeights.SemiBold,
                            satViewport, placedSatLabels, true, Color.FromArgb(180, 250, 204, 21));
                    }
                }
            }

            foreach (var ov in _overlaps)
            {
                var geo = new StreamGeometry();
                using (var ctx = geo.Open())
                {
                    foreach (var poly in ov.OverlapPolygons)
                    {
                        if (poly.Count < 3) continue;
                        var pts = poly.Select(p =>
                        {
                            var g = CoordinateConverter.UtmToLatLon(p.X, p.Y, _zone, _isNorthern);
                            return G2S(g.Latitude, g.Longitude);
                        }).ToList();
                        ctx.BeginFigure(pts[0], true, true);
                        ctx.PolyLineTo(pts.Skip(1).ToList(), true, false);
                    }
                }
                geo.Freeze();
                dc.DrawGeometry(new SolidColorBrush(Color.FromArgb(110, 220, 38, 38)), null, geo);
            }

            if (_settings.ShowDimensions && _dimensions.Count > 0)
            {
                foreach (var d in _dimensions)
                {
                    double dx = d.X2 - d.X1, dy = d.Y2 - d.Y1;
                    double dist = Math.Sqrt(dx * dx + dy * dy);
                    if (dist < 1e-6) continue;
                    double nx = -dy / dist, ny = dx / dist;
                    var g1 = CoordinateConverter.UtmToLatLon(d.X1, d.Y1, _zone, _isNorthern);
                    var g2 = CoordinateConverter.UtmToLatLon(d.X2, d.Y2, _zone, _isNorthern);
                    var go1 = CoordinateConverter.UtmToLatLon(d.X1 + nx * d.OffsetDistance, d.Y1 + ny * d.OffsetDistance, _zone, _isNorthern);
                    var go2 = CoordinateConverter.UtmToLatLon(d.X2 + nx * d.OffsetDistance, d.Y2 + ny * d.OffsetDistance, _zone, _isNorthern);
                    Point sp1 = G2S(g1.Latitude, g1.Longitude), sp2 = G2S(g2.Latitude, g2.Longitude);
                    Point so1 = G2S(go1.Latitude, go1.Longitude), so2 = G2S(go2.Latitude, go2.Longitude);
                    dc.DrawLine(new Pen(Brushes.LightGreen, 0.9) { DashStyle = DashStyles.Dot }, sp1, so1);
                    dc.DrawLine(new Pen(Brushes.LightGreen, 0.9) { DashStyle = DashStyles.Dot }, sp2, so2);
                    dc.DrawLine(new Pen(Brushes.LimeGreen, 1.5), so1, so2);
                    DrawPrintLabelShared(dc, this, new Point((so1.X + so2.X) * 0.5, (so1.Y + so2.Y) * 0.5),
                        $"{PersianTextHelper.FormatNumber(dist, 2, _persianDigits)} m",
                        Color.FromArgb(220, 15, 23, 42), Color.FromRgb(74, 222, 128), 8.2, FontWeights.Bold);
                }
            }

            if (_settings.ShowPins && _pins.Count > 0)
            {
                foreach (var pin in _pins)
                {
                    Point sp = G2S(pin.Latitude, pin.Longitude);
                    dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(245, 158, 11)), new Pen(Brushes.White, 1.0), sp, 3.6, 3.6);
                    DrawPrintLabelShared(dc, this, new Point(sp.X, sp.Y - 12), pin.Title,
                        Color.FromArgb(225, 15, 23, 42), Colors.White, 8.0, FontWeights.SemiBold);
                }
            }

            double pxPerMeter = 1.0 / SatelliteTileService.MetersPerPixel(cLat, zoom);
            DrawNorthArrowShared(dc, this, new Point(28, 38), lightBg: false);
            DrawScaleBarShared(dc, this, new Point(18, h - 20), pxPerMeter, lightBg: false);
        }
    }

    /// <summary>ساخت صفحه دوم چاپ رسمی جهت نمایش تصاویر بازدید میدانی و مدارک پیوست‌شده به ملک</summary>
    public static Grid BuildAttachmentsPageVisual(SurveyFeature feature, PrintSettings settings, bool persianDigits)
    {
        Size pageSize = GetPageSizeDips(settings);
        const double margin = 24.0;
        var root = new Grid { Width = pageSize.Width, Height = pageSize.Height, Background = Brushes.White, FlowDirection = FlowDirection.RightToLeft };
        TextElement.SetFontFamily(root, App.PersianFontFamily);

        var frame = new Border
        {
            Margin = new Thickness(margin),
            BorderBrush = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            BorderThickness = new Thickness(1.6),
            Padding = new Thickness(14)
        };
        var layout = new Grid();
        layout.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        layout.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        var titleBar = new Border
        {
            Background = new SolidColorBrush(Color.FromRgb(30, 58, 95)),
            Padding = new Thickness(12, 8, 12, 8),
            Margin = new Thickness(0, 0, 0, 12)
        };
        titleBar.Child = new TextBlock
        {
            Text = $"پیوست تصاویر و مدارک میدانی — {feature.EffectiveOwnerName}" +
                   (string.IsNullOrWhiteSpace(feature.ParcelNumber) ? "" : $" | پلاک {feature.ParcelNumber}"),
            Foreground = Brushes.White,
            FontSize = 13,
            FontWeight = FontWeights.Bold
        };
        Grid.SetRow(titleBar, 0);
        layout.Children.Add(titleBar);

        var wrap = new WrapPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center };
        double cardW = (pageSize.Width - margin * 2 - 64) / 2.0;
        double cardH = (pageSize.Height - margin * 2 - 120) / 2.0;

        foreach (var att in feature.Attachments.Take(4))
        {
            if (string.IsNullOrWhiteSpace(att.FilePath) || !File.Exists(att.FilePath)) continue;
            try
            {
                var bmp = new BitmapImage();
                bmp.BeginInit();
                bmp.CacheOption = BitmapCacheOption.OnLoad;
                bmp.UriSource = new Uri(att.FilePath, UriKind.Absolute);
                bmp.EndInit();
                bmp.Freeze();

                var card = new Border
                {
                    Width = cardW, Height = cardH,
                    Margin = new Thickness(6),
                    BorderBrush = new SolidColorBrush(Color.FromRgb(148, 163, 184)),
                    BorderThickness = new Thickness(1),
                    Padding = new Thickness(6),
                    Background = new SolidColorBrush(Color.FromRgb(248, 250, 252))
                };
                var g = new Grid();
                g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                var img = new Image { Source = bmp, Stretch = Stretch.Uniform };
                Grid.SetRow(img, 0);
                var cap = new TextBlock
                {
                    Text = string.IsNullOrWhiteSpace(att.Caption) ? Path.GetFileName(att.FilePath) : att.Caption,
                    FontSize = 10, FontWeight = FontWeights.SemiBold,
                    HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 5, 0, 0),
                    Foreground = new SolidColorBrush(Color.FromRgb(30, 41, 59))
                };
                Grid.SetRow(cap, 1);
                g.Children.Add(img); g.Children.Add(cap);
                card.Child = g;
                wrap.Children.Add(card);
            }
            catch { }
        }

        Grid.SetRow(wrap, 1);
        layout.Children.Add(wrap);
        frame.Child = layout;
        root.Children.Add(frame);

        root.Children.Add(new TextBlock
        {
            Text = "توسعه یافته توسط شهرداری بریس",
            FontSize = 7.8,
            Foreground = new SolidColorBrush(Color.FromRgb(100, 116, 139)),
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(margin + 4, 0, margin + 4, 9)
        });
        return root;
    }

    /// <summary>چاپ گروهی چندملکی در یک سند رسمی چندصفحه‌ای (قابل ذخیره مستقیم به عنوان PDF چندصفحه‌ای با Microsoft Print to PDF)</summary>
    public static bool PrintBatchFixedDocument(
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature> selectedFeatures,
        PrintSettings baseSettings,
        bool persianDigits,
        int activeZone,
        bool activeNorthern,
        double fallbackLat,
        double fallbackLon,
        IReadOnlyList<CadDimensionItem>? dimensions = null,
        IReadOnlyList<MapAnnotationPin>? pins = null)
    {
        if (selectedFeatures.Count == 0) return false;

        var dlg = new PrintDialog();
        if (dlg.ShowDialog() != true) return false;

        var pageSize = GetPageSizeDips(baseSettings);
        var fixedDoc = new FixedDocument();
        fixedDoc.DocumentPaginator.PageSize = pageSize;

        foreach (var feat in selectedFeatures)
        {
            var s = CloneSettingsForFeature(baseSettings, feat);
            var visual = BuildOfficialSheetVisual(
                cadModel, feat.Points, feat.Metrics, s, persianDigits,
                activeZone, activeNorthern, fallbackLat, fallbackLon,
                new[] { feat }, Array.Empty<FeatureOverlapInfo>(), dimensions, pins);

            visual.Measure(pageSize);
            visual.Arrange(new Rect(0, 0, pageSize.Width, pageSize.Height));
            visual.UpdateLayout();

            var fp = new FixedPage { Width = pageSize.Width, Height = pageSize.Height };
            fp.Children.Add(visual);
            var pc = new PageContent();
            ((IAddChild)pc).AddChild(fp);
            fixedDoc.Pages.Add(pc);

            if (s.ShowAttachmentsPage && feat.Attachments.Count > 0)
            {
                var attVisual = BuildAttachmentsPageVisual(feat, s, persianDigits);
                attVisual.Measure(pageSize);
                attVisual.Arrange(new Rect(0, 0, pageSize.Width, pageSize.Height));
                attVisual.UpdateLayout();
                var fp2 = new FixedPage { Width = pageSize.Width, Height = pageSize.Height };
                fp2.Children.Add(attVisual);
                var pc2 = new PageContent();
                ((IAddChild)pc2).AddChild(fp2);
                fixedDoc.Pages.Add(pc2);
            }
        }

        dlg.PrintDocument(fixedDoc.DocumentPaginator, $"{baseSettings.ProjectTitle} ({selectedFeatures.Count} برگ)");
        return true;
    }

    /// <summary>خروجی گروهی ۳۰۰ DPI PNG برای تمام قطعات انتخاب‌شده در یک پوشه</summary>
    public static int ExportBatchToPngFolder(
        string folderPath,
        CadRenderModel? cadModel,
        IReadOnlyList<SurveyFeature> selectedFeatures,
        PrintSettings baseSettings,
        bool persianDigits,
        int activeZone,
        bool activeNorthern,
        double fallbackLat,
        double fallbackLon,
        IReadOnlyList<CadDimensionItem>? dimensions = null,
        IReadOnlyList<MapAnnotationPin>? pins = null)
    {
        Directory.CreateDirectory(folderPath);
        int count = 0;
        for (int i = 0; i < selectedFeatures.Count; i++)
        {
            var feat = selectedFeatures[i];
            var s = CloneSettingsForFeature(baseSettings, feat);
            string safeName = string.Join("_", feat.EffectiveOwnerName.Split(Path.GetInvalidFileNameChars())).Trim();
            if (string.IsNullOrWhiteSpace(safeName)) safeName = $"Parcel_{i + 1}";
            string filePath = Path.Combine(folderPath, $"{i + 1:000}_{safeName}.png");
            ExportSheetToPng(filePath, cadModel, feat.Points, feat.Metrics, s, persianDigits,
                activeZone, activeNorthern, fallbackLat, fallbackLon,
                new[] { feat }, Array.Empty<FeatureOverlapInfo>(), dimensions, pins);
            count++;
        }
        return count;
    }

    private static PrintSettings CloneSettingsForFeature(PrintSettings b, SurveyFeature f) => new()
    {
        PaperSize = b.PaperSize,
        Orientation = b.Orientation,
        MapMode = b.MapMode,
        SatelliteProvider = b.SatelliteProvider,
        ProjectTitle = b.ProjectTitle,
        OwnerName = f.EffectiveOwnerName,
        PhoneNumber = f.PhoneNumber,
        ParcelNumber = f.ParcelNumber,
        LandUse = f.LandUse,
        LocationAddress = string.IsNullOrWhiteSpace(f.Address) ? b.LocationAddress : f.Address,
        EngineerOrCompany = b.EngineerOrCompany,
        EngineerLicenseNumber = b.EngineerLicenseNumber,
        LogoPath = b.LogoPath,
        CustomDateShamsi = b.CustomDateShamsi,
        ScaleLabelOverride = b.ScaleLabelOverride,
        Notes = string.IsNullOrWhiteSpace(f.Notes) ? b.Notes : f.Notes,
        IncludeDwgUnderlay = b.IncludeDwgUnderlay,
        GrayscaleDwgUnderlay = b.GrayscaleDwgUnderlay,
        ShowEdgeDistances = b.ShowEdgeDistances,
        ShowInteriorAngles = b.ShowInteriorAngles,
        ShowCoordinatesTable = b.ShowCoordinatesTable,
        ShowEdgesTable = b.ShowEdgesTable,
        UseGroundArea = b.UseGroundArea,
        PrintAllVisibleFeatures = false,
        ShowFeatureOwnerNames = b.ShowFeatureOwnerNames,
        ShowOffsetBuffers = b.ShowOffsetBuffers,
        ShowDimensions = b.ShowDimensions,
        ShowPins = b.ShowPins,
        ShowQrCode = b.ShowQrCode,
        ShowGeoJsonQrCode = b.ShowGeoJsonQrCode,
        ShowAttachmentsPage = b.ShowAttachmentsPage,
        PrintZoomOutFactor = b.PrintZoomOutFactor,
        ShowSignatureBlock = b.ShowSignatureBlock,
        ShowParcelAnalysisInPrint = b.ShowParcelAnalysisInPrint,
        SignatureTitle1 = b.SignatureTitle1,
        SignatureName1 = b.SignatureName1,
        SignatureTitle2 = b.SignatureTitle2,
        SignatureName2 = b.SignatureName2,
        SignatureTitle3 = b.SignatureTitle3,
        SignatureName3 = b.SignatureName3,
        ReportFontName = b.ReportFontName,
        ReportLogoWidthMm = b.ReportLogoWidthMm,
        ReportLogoPosition = b.ReportLogoPosition,
        ShowVertexLabelsOnMap = b.ShowVertexLabelsOnMap,
        ShowUtmCoordsOnMap = b.ShowUtmCoordsOnMap,
        FullWidthMapLayout = b.FullWidthMapLayout,
        PrintLabelScale = b.PrintLabelScale,
        PrintLabelOffsetPx = b.PrintLabelOffsetPx,
        WatermarkText = b.WatermarkText,
        TrackingCode = b.TrackingCode
    };

}
