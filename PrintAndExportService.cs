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
    public static bool PrintTracks(
        ScanResult scan,
        IReadOnlyList<OutputRow> rows,
        AppSettings settings,
        string modeTitle)
    {
        var dialog = new PrintDialog();
        if (dialog.ShowDialog() != true)
            return false;

        double pageWidth = dialog.PrintableAreaWidth > 100 ? dialog.PrintableAreaWidth : 793.7;
        double pageHeight = dialog.PrintableAreaHeight > 100 ? dialog.PrintableAreaHeight : 1122.5;
        double padding = 36;
        int cols = settings.PrintColumns == 2 ? 2 : 1;

        var doc = new FlowDocument
        {
            Background = Brushes.White,
            Foreground = Brushes.Black,
            FontFamily = new FontFamily("Segoe UI"),
            FontSize = settings.PrintFontSize,
            PageWidth = pageWidth,
            PageHeight = pageHeight,
            PagePadding = new Thickness(padding),
            ColumnGap = 18,
            ColumnWidth = cols == 2
                ? Math.Max(180, (pageWidth - padding * 2 - 18) / 2.0)
                : double.PositiveInfinity
        };

        string countSummary = settings.CompactPrint
            ? $"Строк: {rows.Count} (из {scan.Tracks.Count} файлов, сокращённый вывод)"
            : $"Файлов: {scan.Tracks.Count}";

        var header = new Paragraph
        {
            Margin = new Thickness(0, 0, 0, 8),
            Padding = new Thickness(0, 0, 0, 5),
            BorderBrush = Brushes.Black,
            BorderThickness = new Thickness(0, 0, 0, 1)
        };
        header.Inlines.Add(new Run($"L-528: список треков ({scan.SourcePath} • {scan.VolumeLabel})")
        {
            FontWeight = FontWeights.Bold,
            FontSize = settings.PrintFontSize + 2
        });
        header.Inlines.Add(new LineBreak());
        header.Inlines.Add(new Run($"{countSummary}  |  ФС: {scan.FileSystem}  |  {modeTitle}  |  {DateTime.Now:dd.MM.yyyy HH:mm}")
        {
            Foreground = Brushes.DimGray,
            FontSize = Math.Max(7.5, settings.PrintFontSize - 1)
        });
        doc.Blocks.Add(header);

        var monoFont = new FontFamily("Consolas");
        var separatorBrush = new SolidColorBrush(Color.FromRgb(205, 205, 205));
        string? prevFolder = null;

        foreach (var row in rows)
        {
            bool folderChanged = settings.PrintFolderSeparators &&
                                 prevFolder is not null &&
                                 !string.Equals(prevFolder, row.FolderPath, StringComparison.OrdinalIgnoreCase);

            var p = new Paragraph
            {
                Margin = new Thickness(0, folderChanged ? 4 : 0.8, 0, 0.8),
                Padding = new Thickness(0, folderChanged ? 3 : 0, 0, 0),
                BorderBrush = folderChanged ? separatorBrush : null,
                BorderThickness = folderChanged ? new Thickness(0, 0.6, 0, 0) : new Thickness(0),
                LineHeight = settings.PrintFontSize * 1.32,
                KeepTogether = true
            };

            p.Inlines.Add(new Run($"{row.NumberLabel} - ")
            {
                FontFamily = monoFont,
                FontWeight = FontWeights.SemiBold
            });
            p.Inlines.Add(new Run(row.PathLabel));

            if (!string.IsNullOrEmpty(row.CountLabel))
            {
                p.Inlines.Add(new Run(row.CountLabel)
                {
                    Foreground = Brushes.DimGray
                });
            }

            doc.Blocks.Add(p);
            prevFolder = row.FolderPath;
        }

        dialog.PrintDocument(((IDocumentPaginatorSource)doc).DocumentPaginator, $"L-528 список ({rows.Count})");
        return true;
    }

    public static void ExportTxt(string filePath, IReadOnlyList<OutputRow> rows)
    {
        var sb = new StringBuilder(rows.Count * 56);
        foreach (var row in rows)
            sb.AppendLine(row.DisplayLine);

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static void ExportHtml(
        string filePath,
        ScanResult scan,
        IReadOnlyList<OutputRow> rows,
        AppSettings settings,
        string modeTitle)
    {
        int cols = settings.PrintColumns == 2 ? 2 : 1;
        string fontSizeCss = settings.PrintFontSize.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);

        string countSummary = settings.CompactPrint
            ? $"Строк: {rows.Count} (из {scan.Tracks.Count} файлов, сокращённый вывод)"
            : $"Файлов: {scan.Tracks.Count}";

        var sb = new StringBuilder(rows.Count * 112);
        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"ru\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine($"<title>L-528 список треков — {WebUtility.HtmlEncode(scan.VolumeLabel)}</title>");
        sb.AppendLine("<style>");
        sb.AppendLine("@page { size: A4; margin: 12mm; }");
        sb.AppendLine($"body {{ font-family: 'Segoe UI', Arial, sans-serif; font-size: {fontSizeCss}pt; color: #111; margin: 16px; }}");
        sb.AppendLine(".bar { display: flex; justify-content: space-between; align-items: center; border-bottom: 1.5px solid #222; padding-bottom: 6px; margin-bottom: 10px; }");
        sb.AppendLine(".meta { color: #555; font-size: 0.88em; margin-top: 2px; }");
        sb.AppendLine(".btn { padding: 6px 14px; font-size: 13px; cursor: pointer; background: #1e293b; color: #fff; border: none; border-radius: 5px; }");
        sb.AppendLine($".list {{ column-count: {cols}; column-gap: 18px; }}");
        sb.AppendLine(".row { break-inside: avoid; padding: 1.5px 0; line-height: 1.32; overflow-wrap: anywhere; }");
        sb.AppendLine(".row.sep { border-top: 1px solid #d0d0d0; margin-top: 4px; padding-top: 4px; }");
        sb.AppendLine(".num { font-family: Consolas, 'Courier New', monospace; font-weight: 700; white-space: nowrap; }");
        sb.AppendLine(".cnt { color: #555; white-space: nowrap; }");
        sb.AppendLine("@media print { body { margin: 0; } .no-print { display: none; } }");
        sb.AppendLine("</style>");
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("<div class=\"bar\">");
        sb.AppendLine("<div>");
        sb.AppendLine($"<div><strong>L-528: список треков ({WebUtility.HtmlEncode(scan.SourcePath)} • {WebUtility.HtmlEncode(scan.VolumeLabel)})</strong></div>");
        sb.AppendLine($"<div class=\"meta\">{WebUtility.HtmlEncode(countSummary)} | ФС: {WebUtility.HtmlEncode(scan.FileSystem)} | {WebUtility.HtmlEncode(modeTitle)} | {DateTime.Now:dd.MM.yyyy HH:mm}</div>");
        sb.AppendLine("</div>");
        sb.AppendLine("<button class=\"btn no-print\" onclick=\"window.print()\">Печать</button>");
        sb.AppendLine("</div>");
        sb.AppendLine("<div class=\"list\">");

        string? prevFolder = null;
        foreach (var row in rows)
        {
            bool folderChanged = settings.PrintFolderSeparators &&
                                 prevFolder is not null &&
                                 !string.Equals(prevFolder, row.FolderPath, StringComparison.OrdinalIgnoreCase);

            string cls = folderChanged ? "row sep" : "row";
            sb.Append($"<div class=\"{cls}\"><span class=\"num\">{WebUtility.HtmlEncode(row.NumberLabel)} - </span>");
            sb.Append(WebUtility.HtmlEncode(row.PathLabel));
            if (!string.IsNullOrEmpty(row.CountLabel))
                sb.Append($"<span class=\"cnt\">{WebUtility.HtmlEncode(row.CountLabel)}</span>");
            sb.AppendLine("</div>");

            prevFolder = row.FolderPath;
        }

        sb.AppendLine("</div>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        File.WriteAllText(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    public static string BuildClipboardText(IReadOnlyList<OutputRow> rows)
    {
        var sb = new StringBuilder(rows.Count * 56);
        foreach (var row in rows)
            sb.AppendLine(row.DisplayLine);
        return sb.ToString();
    }
}