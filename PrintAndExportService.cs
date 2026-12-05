using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;

namespace L528TrackList;

public static class PrintAndExportService
{
    private sealed class NumberedDocumentPaginator : DocumentPaginator
    {
        private readonly DocumentPaginator _inner;
        private readonly string _runningHeader;
        private readonly string _footerLeft;
        private readonly bool _showPageNumbers;
        private readonly double _pixelsPerDip;
        private readonly Typeface _regularTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Normal, FontStretches.Normal);
        private readonly Typeface _boldTypeface = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal);
        private readonly Brush _mutedBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));
        private readonly Brush _pageNumBrush = new SolidColorBrush(Color.FromRgb(15, 23, 42));
        private readonly Pen _linePen = new(new SolidColorBrush(Color.FromRgb(203, 213, 225)), 0.85);

        public NumberedDocumentPaginator(
            DocumentPaginator inner,
            string runningHeader,
            string footerLeft,
            bool showPageNumbers,
            double pixelsPerDip)
        {
            _inner = inner;
            _runningHeader = runningHeader;
            _footerLeft = footerLeft;
            _showPageNumbers = showPageNumbers;
            _pixelsPerDip = pixelsPerDip > 0 ? pixelsPerDip : 1.0;

            _mutedBrush.Freeze();
            _pageNumBrush.Freeze();
            _linePen.Freeze();

            _inner.ComputePageCount();
        }

        public override bool IsPageCountValid => _inner.IsPageCountValid;
        public override int PageCount => _inner.PageCount;

        public override Size PageSize
        {
            get => _inner.PageSize;
            set => _inner.PageSize = value;
        }

        public override IDocumentPaginatorSource Source => _inner.Source;

        public override DocumentPage GetPage(int pageNumber)
        {
            var page = _inner.GetPage(pageNumber);
            if (page == DocumentPage.Missing)
                return page;

            var container = new ContainerVisual();
            container.Children.Add(page.Visual);

            var overlay = new DrawingVisual();
            using (var dc = overlay.RenderOpen())
            {
                double w = page.Size.Width;
                double h = page.Size.Height;
                const double marginX = 36;

                if (pageNumber > 0)
                {
                    var topText = new FormattedText(
                        _runningHeader,
                        CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight,
                        _regularTypeface,
                        8.0,
                        _mutedBrush,
                        _pixelsPerDip)
                    {
                        MaxTextWidth = Math.Max(100, w - marginX * 2),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    dc.DrawText(topText, new Point(marginX, 15));
                    dc.DrawLine(_linePen, new Point(marginX, 29), new Point(w - marginX, 29));
                }

                if (_showPageNumbers)
                {
                    double lineY = h - 40;
                    dc.DrawLine(_linePen, new Point(marginX, lineY), new Point(w - marginX, lineY));

                    int totalPages = Math.Max(1, PageCount);
                    var pageNumText = new FormattedText(
                        $"Стр. {pageNumber + 1} из {totalPages}",
                        CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight,
                        _boldTypeface,
                        11.5,
                        _pageNumBrush,
                        _pixelsPerDip);

                    double rightX = Math.Max(marginX, w - marginX - pageNumText.Width);
                    dc.DrawText(pageNumText, new Point(rightX, lineY + 6));

                    var leftText = new FormattedText(
                        _footerLeft,
                        CultureInfo.CurrentCulture,
                        FlowDirection.LeftToRight,
                        _regularTypeface,
                        8.5,
                        _mutedBrush,
                        _pixelsPerDip)
                    {
                        MaxTextWidth = Math.Max(80, rightX - marginX - 16),
                        MaxLineCount = 1,
                        Trimming = TextTrimming.CharacterEllipsis
                    };
                    dc.DrawText(leftText, new Point(marginX, lineY + 8));
                }
            }

            container.Children.Add(overlay);
            return new DocumentPage(container, page.Size, page.BleedBox, page.ContentBox);
        }
    }

    public static bool PrintTracks(
        ScanResult scan,
        IReadOnlyList<OutputRow> rows,
        AppSettings settings,
        string modeTitle,
        double pixelsPerDip)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
            return false;

        double pageWidth = dialog.PrintableAreaWidth > 100 ? dialog.PrintableAreaWidth : 793.7;
        double pageHeight = dialog.PrintableAreaHeight > 100 ? dialog.PrintableAreaHeight : 1122.5;
        const double sideMargin = 36;
        double bottomMargin = settings.PrintPageNumbers ? 56 : 36;
        int cols = settings.PrintColumns == 2 ? 2 : 1;

        var doc = new FlowDocument
        {
            Background = Brushes.White,
            Foreground = new SolidColorBrush(Color.FromRgb(15, 23, 42)),
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = settings.PrintFontSize,
            PageWidth = pageWidth,
            PageHeight = pageHeight,
            PagePadding = new Thickness(sideMargin, 38, sideMargin, bottomMargin),
            ColumnGap = 18,
            ColumnWidth = cols == 2
                ? Math.Max(180, (pageWidth - sideMargin * 2 - 18) / 2.0)
                : double.PositiveInfinity
        };

        var accentBlue = new SolidColorBrush(Color.FromRgb(29, 78, 216));
        var headerBg = new SolidColorBrush(Color.FromRgb(241, 245, 249));
        var groupBg = new SolidColorBrush(Color.FromRgb(248, 250, 252));
        var groupBorder = new SolidColorBrush(Color.FromRgb(59, 130, 246));
        var mutedBrush = new SolidColorBrush(Color.FromRgb(100, 116, 139));
        var artistBrush = new SolidColorBrush(Color.FromRgb(71, 85, 105));
        var prefixBrush = new SolidColorBrush(Color.FromRgb(30, 41, 59));
        var separatorBrush = new SolidColorBrush(Color.FromRgb(226, 232, 240));
        var monoFont = new FontFamily("Consolas");

        string metaSummary = BuildSummaryLine(scan, rows, settings, modeTitle);

        var titleCard = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, 10),
            Padding = new Thickness(10, 7, 10, 7),
            Background = headerBg,
            BorderBrush = accentBlue,
            BorderThickness = new Thickness(3, 0, 0, 0),
            KeepTogether = true
        };
        titleCard.Inlines.Add(new Run($"L-528: список аудиофайлов — {scan.VolumeLabel} ({scan.SourcePath})")
        {
            FontWeight = FontWeights.Bold,
            FontSize = settings.PrintFontSize + 2.2
        });
        titleCard.Inlines.Add(new LineBreak());
        titleCard.Inlines.Add(new Run(metaSummary)
        {
            Foreground = mutedBrush,
            FontSize = Math.Max(7.5, settings.PrintFontSize - 1.1)
        });
        doc.Blocks.Add(titleCard);

        string? prevFolder = null;

        foreach (var row in rows)
        {
            double indentPx = row.IndentLevel * 12.0;

            if (row.IsGroupHeader)
            {
                var gp = new Paragraph
                {
                    Margin = new Thickness(indentPx, row.IndentLevel == 0 ? 7 : 4, 0, 2),
                    Padding = new Thickness(7, 3.5, 7, 3.5),
                    Background = groupBg,
                    BorderBrush = groupBorder,
                    BorderThickness = new Thickness(2.5, 0, 0, 0.5),
                    KeepTogether = true,
                    KeepWithNext = true
                };
                gp.Inlines.Add(new Run(row.PathLabel)
                {
                    FontWeight = FontWeights.SemiBold,
                    FontSize = settings.PrintFontSize + 0.3
                });
                if (!string.IsNullOrEmpty(row.GroupMetaLabel))
                {
                    gp.Inlines.Add(new Run($"   [{row.GroupMetaLabel}]")
                    {
                        Foreground = mutedBrush,
                        FontFamily = monoFont,
                        FontSize = Math.Max(7.5, settings.PrintFontSize - 0.8)
                    });
                }

                doc.Blocks.Add(gp);
                prevFolder = row.FolderPath;
                continue;
            }

            bool folderChanged = !settings.GroupByFolder &&
                                 settings.PrintFolderSeparators &&
                                 prevFolder is not null &&
                                 !string.Equals(prevFolder, row.FolderPath, StringComparison.OrdinalIgnoreCase);

            var p = new Paragraph
            {
                Margin = new Thickness(indentPx, folderChanged ? 4.5 : 0.6, 0, 0.6),
                Padding = new Thickness(0, folderChanged ? 3.5 : 0.8, 0, 1.2),
                BorderBrush = separatorBrush,
                BorderThickness = folderChanged ? new Thickness(0, 0.9, 0, 0.4) : new Thickness(0, 0, 0, 0.4),
                LineHeight = settings.PrintFontSize * 1.34,
                KeepTogether = true
            };

            if (!string.IsNullOrEmpty(row.PrefixPathLabel))
            {
                p.Inlines.Add(new Run($"{row.PrefixPathLabel} — ")
                {
                    FontWeight = FontWeights.SemiBold,
                    Foreground = prefixBrush
                });
            }

            p.Inlines.Add(new Run($"{row.NumberLabel} ")
            {
                FontFamily = monoFont,
                FontWeight = FontWeights.Bold,
                Foreground = accentBlue
            });
            p.Inlines.Add(new Run("— ")
            {
                Foreground = mutedBrush
            });

            if (!string.IsNullOrEmpty(row.ArtistLabel))
            {
                p.Inlines.Add(new Run(row.ArtistLabel)
                {
                    Foreground = artistBrush,
                    FontStyle = FontStyles.Italic
                });
            }

            p.Inlines.Add(new Run(row.PathLabel));

            if (!string.IsNullOrEmpty(row.CountLabel))
            {
                p.Inlines.Add(new Run(row.CountLabel)
                {
                    Foreground = mutedBrush
                });
            }

            if (!string.IsNullOrEmpty(row.DurationLabel))
            {
                p.Inlines.Add(new Run($"  [{row.DurationLabel}]")
                {
                    FontFamily = monoFont,
                    Foreground = mutedBrush,
                    FontSize = Math.Max(7.5, settings.PrintFontSize - 0.6)
                });
            }

            doc.Blocks.Add(p);
            prevFolder = row.FolderPath;
        }

        var innerPaginator = ((IDocumentPaginatorSource)doc).DocumentPaginator;
        var paginator = new NumberedDocumentPaginator(
            innerPaginator,
            runningHeader: $"L-528: {scan.VolumeLabel} ({scan.SourcePath})",
            footerLeft: $"L-528 TrackList • {scan.VolumeLabel} • {DateTime.Now:dd.MM.yyyy}",
            showPageNumbers: settings.PrintPageNumbers,
            pixelsPerDip: pixelsPerDip);

        dialog.PrintDocument(paginator, $"L-528 список ({scan.Tracks.Count})");
        return true;
    }

    public static void ExportTxt(string filePath, IReadOnlyList<OutputRow> rows)
    {
        WriteTextAtomic(filePath, BuildClipboardText(rows));
    }

    public static void ExportHtml(
        string filePath,
        ScanResult scan,
        IReadOnlyList<OutputRow> rows,
        AppSettings settings,
        string modeTitle)
    {
        int cols = settings.PrintColumns == 2 ? 2 : 1;
        string fontSizeCss = settings.PrintFontSize.ToString("0.#", CultureInfo.InvariantCulture);
        string metaSummary = BuildSummaryLine(scan, rows, settings, modeTitle);
        string footerLabel = $"L-528 • {scan.VolumeLabel} • {DateTime.Now:dd.MM.yyyy}".Replace("\\", "\\\\").Replace("\"", "\\\"");

        var sb = new StringBuilder(rows.Count * 150);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"ru\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine($"<title>L-528 список треков — {WebUtility.HtmlEncode(scan.VolumeLabel)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("@page {");
        sb.AppendLine("  size: A4;");
        sb.AppendLine("  margin: 12mm 12mm 18mm 12mm;");
        if (settings.PrintPageNumbers)
        {
            sb.AppendLine($"  @bottom-left {{ content: \"{footerLabel}\"; font-family: 'Segoe UI', Arial, sans-serif; font-size: 8.5pt; color: #64748b; }}");
            sb.AppendLine("  @bottom-right { content: \"Стр. \" counter(page) \" из \" counter(pages); font-family: 'Segoe UI', Arial, sans-serif; font-size: 11.5pt; font-weight: 700; color: #0f172a; }");
        }
        sb.AppendLine("}");
        sb.AppendLine("* { box-sizing: border-box; }");
        sb.AppendLine($"body {{ font-family: 'Segoe UI', Arial, sans-serif; font-size: {fontSizeCss}pt; color: #0f172a; margin: 18px; -webkit-print-color-adjust: exact; print-color-adjust: exact; }}");
        sb.AppendLine(".header { display: flex; justify-content: space-between; align-items: center; gap: 12px; background: #f1f5f9; border-left: 4px solid #1d4ed8; padding: 10px 14px; border-radius: 4px; margin-bottom: 12px; }");
        sb.AppendLine(".title { font-size: 1.22em; font-weight: 700; color: #0f172a; }");
        sb.AppendLine(".meta { color: #475569; font-size: 0.88em; margin-top: 3px; }");
        sb.AppendLine(".btn { padding: 7px 16px; font-size: 13px; font-weight: 600; cursor: pointer; background: #1d4ed8; color: #fff; border: none; border-radius: 6px; white-space: nowrap; }");
        sb.AppendLine(".btn:hover { background: #1e40af; }");
        sb.AppendLine($".list {{ column-count: {cols}; column-gap: 20px; }}");
        sb.AppendLine(".group { break-inside: avoid; break-after: avoid; page-break-after: avoid; background: #f8fafc; border-left: 3px solid #3b82f6; border-bottom: 1px solid #e2e8f0; padding: 4px 8px; margin: 7px 0 3px 0; display: flex; justify-content: space-between; align-items: baseline; gap: 8px; border-radius: 2px; }");
        sb.AppendLine(".group-title { font-weight: 700; color: #0f172a; overflow-wrap: anywhere; }");
        sb.AppendLine(".group-meta { font-family: Consolas, 'Courier New', monospace; font-size: 0.88em; color: #64748b; white-space: nowrap; }");
        sb.AppendLine(".row { break-inside: avoid; display: flex; align-items: baseline; gap: 6px; padding: 2.2px 2px; border-bottom: 1px solid #f1f5f9; line-height: 1.32; }");
        sb.AppendLine(".row.sep { border-top: 1px solid #cbd5e1; margin-top: 5px; padding-top: 4px; }");
        sb.AppendLine(".prefix { font-weight: 600; color: #1e293b; }");
        sb.AppendLine(".num { font-family: Consolas, 'Courier New', monospace; font-weight: 700; color: #1d4ed8; white-space: nowrap; font-variant-numeric: tabular-nums; }");
        sb.AppendLine(".main { flex: 1; min-width: 0; overflow-wrap: anywhere; }");
        sb.AppendLine(".artist { color: #475569; font-style: italic; }");
        sb.AppendLine(".cnt { color: #64748b; white-space: nowrap; }");
        sb.AppendLine(".dur { font-family: Consolas, 'Courier New', monospace; font-size: 0.9em; color: #64748b; white-space: nowrap; font-variant-numeric: tabular-nums; margin-left: auto; }");
        sb.AppendLine("@media print { body { margin: 0; } .no-print { display: none; } }");
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("<div class=\"header\">");
        sb.AppendLine("<div>");
        sb.AppendLine($"<div class=\"title\">L-528: список аудиофайлов — {WebUtility.HtmlEncode(scan.VolumeLabel)} ({WebUtility.HtmlEncode(scan.SourcePath)})</div>");
        sb.AppendLine($"<div class=\"meta\">{WebUtility.HtmlEncode(metaSummary)}</div>");
        sb.AppendLine("</div>");
        sb.AppendLine("<button class=\"btn no-print\" onclick=\"window.print()\">Печать</button>");
        sb.AppendLine("</div>");
        sb.AppendLine("<div class=\"list\">");

        string? prevFolder = null;
        foreach (var row in rows)
        {
            int indentPx = row.IndentLevel * 12;
            string indentAttr = indentPx > 0 ? $" style=\"margin-left: {indentPx}px;\"" : string.Empty;

            if (row.IsGroupHeader)
            {
                sb.Append($"<div class=\"group\"{indentAttr}>");
                sb.Append($"<span class=\"group-title\">{WebUtility.HtmlEncode(row.PathLabel)}</span>");
                if (!string.IsNullOrEmpty(row.GroupMetaLabel))
                    sb.Append($"<span class=\"group-meta\">{WebUtility.HtmlEncode(row.GroupMetaLabel)}</span>");
                sb.AppendLine("</div>");
                prevFolder = row.FolderPath;
                continue;
            }

            bool folderChanged = !settings.GroupByFolder &&
                                 settings.PrintFolderSeparators &&
                                 prevFolder is not null &&
                                 !string.Equals(prevFolder, row.FolderPath, StringComparison.OrdinalIgnoreCase);

            string cls = folderChanged ? "row sep" : "row";

            sb.Append($"<div class=\"{cls}\"{indentAttr}>");
            sb.Append("<span class=\"main\">");
            if (!string.IsNullOrEmpty(row.PrefixPathLabel))
                sb.Append($"<span class=\"prefix\">{WebUtility.HtmlEncode(row.PrefixPathLabel)} — </span>");
            sb.Append($"<span class=\"num\">{WebUtility.HtmlEncode(row.NumberLabel)}</span> - ");
            if (!string.IsNullOrEmpty(row.ArtistLabel))
                sb.Append($"<span class=\"artist\">{WebUtility.HtmlEncode(row.ArtistLabel)}</span>");
            sb.Append(WebUtility.HtmlEncode(row.PathLabel));
            if (!string.IsNullOrEmpty(row.CountLabel))
                sb.Append($"<span class=\"cnt\">{WebUtility.HtmlEncode(row.CountLabel)}</span>");
            sb.Append("</span>");
            if (!string.IsNullOrEmpty(row.DurationLabel))
                sb.Append($"<span class=\"dur\">{WebUtility.HtmlEncode(row.DurationLabel)}</span>");
            sb.AppendLine("</div>");

            prevFolder = row.FolderPath;
        }

        sb.AppendLine("</div>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        WriteTextAtomic(filePath, sb.ToString());
    }

    public static string BuildClipboardText(IReadOnlyList<OutputRow> rows)
    {
        var sb = new StringBuilder(rows.Count * 64);
        bool firstLine = true;

        foreach (var row in rows)
        {
            string indent = row.IndentLevel > 0 ? new string(' ', row.IndentLevel * 2) : string.Empty;

            if (row.IsGroupHeader)
            {
                if (!firstLine && row.IndentLevel == 0)
                    sb.AppendLine();
                sb.Append(indent);
                sb.AppendLine($"=== {row.DisplayLine} ===");
            }
            else
            {
                sb.Append(indent);
                sb.AppendLine(row.DisplayLine);
            }

            firstLine = false;
        }

        return sb.ToString();
    }

    private static string BuildSummaryLine(ScanResult scan, IReadOnlyList<OutputRow> rows, AppSettings settings, string modeTitle)
    {
        int trackRowCount = rows.Count(r => !r.IsGroupHeader);
        var parts = new List<string>
        {
            settings.CompactPrint && trackRowCount != scan.Tracks.Count
                ? $"Строк: {trackRowCount} (из {scan.Tracks.Count} файлов)"
                : $"Файлов: {scan.Tracks.Count}"
        };

        if (settings.ShowDuration && scan.TotalDuration is TimeSpan total)
            parts.Add($"Общая длительность: {AudioMetadataReader.FormatDuration(total)}");

        parts.Add($"ФС: {scan.FileSystem}");
        parts.Add(modeTitle);
        parts.Add(DateTime.Now.ToString("dd.MM.yyyy HH:mm"));

        return string.Join("  |  ", parts);
    }

    private static void WriteTextAtomic(string targetPath, string content)
    {
        if (!FatAudioScanner.IsSafeLocalPath(targetPath))
            throw new ArgumentException("Сохранение доступно только на локальный диск.");

        var dir = Path.GetDirectoryName(targetPath);
        if (string.IsNullOrEmpty(dir))
            throw new ArgumentException("Некорректный путь сохранения.");

        Directory.CreateDirectory(dir);
        var tempPath = Path.Combine(dir, $".l528_{Guid.NewGuid():N}.tmp");

        try
        {
            File.WriteAllText(tempPath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
            File.Move(tempPath, targetPath, overwrite: true);
            tempPath = string.Empty;
        }
        finally
        {
            if (!string.IsNullOrEmpty(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }
}