using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using CheckControl.Core.Data;
using CheckControl.Core.Import;
using CheckControl.Core.Models;
using DocumentFormat.OpenXml;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using Microsoft.EntityFrameworkCore;

namespace CheckControl.Core.Export;

/// <summary>
/// Экспортирует из БД чеки с ошибками, максимально повторяя структуру,
/// столбцы и ссылки исходного загруженного документа (XLSX, CSV или XML),
/// без пустых строк и с корректным разделителем ';' для Excel.
/// </summary>
public sealed class ErrorReceiptExportService
{
    private readonly CheckControlDbContextFactory _factory;

    public ErrorReceiptExportService(CheckControlDbContextFactory factory)
    {
        _factory = factory ?? throw new ArgumentNullException(nameof(factory));
    }

    public async Task<ErrorExportResult> ExportPackageAsync(
        int packageId,
        string outputPath,
        ErrorExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
            throw new ArgumentException("Не указан путь для сохранения файла.", nameof(outputPath));

        options ??= new ErrorExportOptions();
        var result = new ErrorExportResult();

        using var db = _factory.CreateDbContext();
        var package = await db.Packages.AsNoTracking()
            .FirstOrDefaultAsync(p => p.Id == packageId, cancellationToken);

        if (package is null)
            return result;

        var keepLines = await CollectPackageErrorLinesAsync(db, packageId, options, cancellationToken);
        if (keepLines.Count == 0)
            return result;

        var pkgResult = await ExportSinglePackageInternalAsync(db, package, keepLines, outputPath, cancellationToken);
        if (pkgResult is not null)
            result.Packages.Add(pkgResult);

        return result;
    }

    public async Task<ErrorExportResult> ExportAllAsync(
        string outputDirectory,
        ErrorExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
            throw new ArgumentException("Не указана папка для сохранения файлов.", nameof(outputDirectory));

        Directory.CreateDirectory(outputDirectory);
        options ??= new ErrorExportOptions();
        var result = new ErrorExportResult();

        using var db = _factory.CreateDbContext();
        var packages = await db.Packages.AsNoTracking()
            .OrderBy(p => p.Id)
            .ToListAsync(cancellationToken);

        foreach (var package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var keepLines = await CollectPackageErrorLinesAsync(db, package.Id, options, cancellationToken);
            if (keepLines.Count == 0) continue;

            var extension = ExtensionFor(package.Format);
            var baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(package.FileName));
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "package";

            var outputPath = Path.Combine(outputDirectory, $"{baseName}_ошибки_p{package.Id}{extension}");
            var pkgResult = await ExportSinglePackageInternalAsync(db, package, keepLines, outputPath, cancellationToken);
            if (pkgResult is not null)
                result.Packages.Add(pkgResult);
        }

        return result;
    }

    /// <summary>
    /// Экспортирует только чеки с ошибками по переданному списку ID (из фильтров ИП/СНО/НДС),
    /// полностью сохраняя структуру, колонки и ссылки исходного загруженного Excel/CSV/XML файла.
    /// </summary>
    public async Task<ErrorExportResult> ExportByReceiptIdsAsync(
        IReadOnlyCollection<long> receiptIds,
        string outputDirectory,
        int? filterPackageId = null,
        CancellationToken cancellationToken = default)
    {
        if (receiptIds is null || receiptIds.Count == 0)
            throw new ArgumentException("Нет чеков с ошибками для экспорта.", nameof(receiptIds));

        Directory.CreateDirectory(outputDirectory);
        var result = new ErrorExportResult();

        using var db = _factory.CreateDbContext();

        var query = db.Receipts.AsNoTracking()
            .Where(r => receiptIds.Contains(r.Id));

        if (filterPackageId.HasValue)
            query = query.Where(r => r.ImportPackageId == filterPackageId.Value);

        var selected = await query
            .Select(r => new { r.Id, r.ImportPackageId, r.SourceRowNumber })
            .ToListAsync(cancellationToken);

        foreach (var group in selected.GroupBy(r => r.ImportPackageId))
        {
            cancellationToken.ThrowIfCancellationRequested();

            var package = await db.Packages.AsNoTracking()
                .FirstOrDefaultAsync(p => p.Id == group.Key, cancellationToken);
            if (package is null) continue;

            var keepLines = group
                .Where(r => r.SourceRowNumber > 0)
                .Select(r => r.SourceRowNumber)
                .ToHashSet();

            if (keepLines.Count == 0) continue;

            var extension = ExtensionFor(package.Format);
            var baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(package.FileName));
            if (string.IsNullOrWhiteSpace(baseName)) baseName = "package";

            var outputPath = Path.Combine(outputDirectory, $"{baseName}_ошибки_p{package.Id}{extension}");
            var pkgResult = await ExportSinglePackageInternalAsync(db, package, keepLines, outputPath, cancellationToken);
            if (pkgResult is not null)
                result.Packages.Add(pkgResult);
        }

        return result;
    }

    private static async Task<HashSet<int>> CollectPackageErrorLinesAsync(
        CheckControlDbContext db,
        int packageId,
        ErrorExportOptions options,
        CancellationToken cancellationToken)
    {
        var lines = new HashSet<int>();

        var receiptLines = await db.Receipts.AsNoTracking()
            .Where(r => r.ImportPackageId == packageId && r.SourceRowNumber > 0 &&
                        (r.ValidationStatus == ValidationStatus.Error ||
                         (options.IncludeWarnings && r.ValidationStatus == ValidationStatus.Warning)))
            .Select(r => r.SourceRowNumber)
            .ToListAsync(cancellationToken);

        foreach (var line in receiptLines)
            lines.Add(line);

        var logLines = await db.RowLogs.AsNoTracking()
            .Where(l => l.ImportPackageId == packageId && l.SourceLine > 0 &&
                        (l.Status == RowStatus.Error ||
                         (options.IncludeWarnings && l.Status == RowStatus.Warning) ||
                         (options.IncludeDuplicates && l.Status != RowStatus.Error && l.Status != RowStatus.Warning &&
                          l.Message != null && (l.Message.Contains("дубликат") || l.Message.Contains("Дубликат")))))
            .Select(l => l.SourceLine)
            .ToListAsync(cancellationToken);

        foreach (var line in logLines)
            lines.Add(line);

        return lines;
    }

    private static async Task<ErrorExportPackageResult?> ExportSinglePackageInternalAsync(
        CheckControlDbContext db,
        ImportPackage package,
        HashSet<int> keepLines,
        string outputPath,
        CancellationToken cancellationToken)
    {
        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);

        var source = await db.ImportSourceFiles.AsNoTracking()
            .FirstOrDefaultAsync(s => s.ImportPackageId == package.Id, cancellationToken);

        int exported;
        bool usedFallback = false;

        if (source?.Content is { Length: > 0 } snapshot)
        {
            exported = package.Format switch
            {
                FileFormat.Xlsx => ExportXlsxFromSnapshot(snapshot, keepLines, outputPath, cancellationToken),
                FileFormat.Xml => ExportXmlFromSnapshot(snapshot, keepLines, outputPath),
                _ => ExportCsvFromSnapshot(snapshot, keepLines, outputPath)
            };
        }
        else
        {
            var rows = LoadFallbackRows(db, package.Id, keepLines);
            if (rows.Count == 0) return null;

            exported = package.Format switch
            {
                FileFormat.Xlsx => BuildFallbackXlsx(rows, outputPath),
                FileFormat.Xml => BuildFallbackXml(rows, package.SourceName, outputPath),
                _ => BuildFallbackCsv(rows, outputPath)
            };
            usedFallback = true;
        }

        return new ErrorExportPackageResult
        {
            PackageId = package.Id,
            PackageName = package.FileName,
            Format = package.Format,
            OutputPath = outputPath,
            ErrorRows = keepLines.Count,
            ExportedRows = exported,
            UsedFallback = usedFallback,
            Message = $"Пакет «{package.FileName}»: выгружено чеков с ошибками — {exported} (исходная структура и ссылки сохранены)."
        };
    }

    // ---------- Экспорт из исходного снимка (без пустых строк, разделитель ';') ----------

    private static int ExportCsvFromSnapshot(
        byte[] snapshot,
        HashSet<int> keepLines,
        string outputPath)
    {
        var text = ReceiptFileParser.DecodeText(snapshot, out _, out _);
        var sourceDelimiter = CsvTokenizer.DetectDelimiter(text);
        var rows = CsvTokenizer.Parse(text, sourceDelimiter);
        if (rows.Count == 0) return 0;

        // Для русского Excel всегда используем ';', чтобы столбцы не склеивались в одну колонку
        const char excelDelimiter = ';';

        bool hasHeader = rows[0].Count > 0 &&
            !ReceiptMapper.TryParseDate(rows[0][0].Trim().TrimStart('\uFEFF'), out _);

        var outputRows = new List<List<string>>();
        if (hasHeader)
        {
            outputRows.Add(rows[0]);
        }
        else
        {
            outputRows.Add(CsvHeaderResolver.Resolve(rows[0]).Headers);
        }

        int exported = 0;
        int startIndex = hasHeader ? 1 : 0;
        for (int i = startIndex; i < rows.Count; i++)
        {
            int lineNumber = i + 1;
            if (!keepLines.Contains(lineNumber))
                continue;
            outputRows.Add(rows[i]);
            exported++;
        }

        var sb = new StringBuilder();
        foreach (var row in outputRows)
        {
            sb.AppendLine(string.Join(excelDelimiter, row.Select(cell => EscapeCsvCell(cell, excelDelimiter))));
        }

        var utf8Bom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true);
        File.WriteAllText(outputPath, sb.ToString(), utf8Bom);
        return exported;
    }

    private static int ExportXlsxFromSnapshot(
        byte[] snapshot,
        HashSet<int> keepLines,
        string outputPath,
        CancellationToken cancellationToken)
    {
        File.WriteAllBytes(outputPath, snapshot);
        using var document = SpreadsheetDocument.Open(outputPath, isEditable: true);
        var workbookPart = document.WorkbookPart;
        var sheet = workbookPart?.Workbook?.Descendants<Sheet>().FirstOrDefault();
        if (workbookPart is null || sheet?.Id?.Value is not { Length: > 0 } relId)
            return 0;

        if (workbookPart.GetPartById(relId) is not WorksheetPart worksheetPart)
            return 0;

        var sheetData = worksheetPart.Worksheet?.GetFirstChild<SheetData>();
        if (sheetData is null)
            return 0;

        var allRows = sheetData.Elements<Row>().ToList();
        if (allRows.Count == 0)
            return 0;

        var firstRow = allRows[0];
        var rowsToKeep = new List<Row> { firstRow };
        int exported = 0;

        for (int i = 1; i < allRows.Count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var row = allRows[i];
            int lineNum = (int)(row.RowIndex?.Value ?? (uint)(i + 1));
            if (keepLines.Contains(lineNum))
            {
                rowsToKeep.Add(row);
                exported++;
            }
            else
            {
                row.Remove();
            }
        }

        uint newRowIdx = 1;
        foreach (var row in rowsToKeep)
        {
            row.RowIndex = newRowIdx;
            foreach (var cell in row.Elements<Cell>())
            {
                var cellRef = cell.CellReference?.Value;
                if (!string.IsNullOrEmpty(cellRef))
                {
                    var colLetters = new string(cellRef.TakeWhile(char.IsLetter).ToArray());
                    cell.CellReference = colLetters + newRowIdx;
                }
            }
            newRowIdx++;
        }

        worksheetPart.Worksheet!.Save();
        return exported;
    }

    private static int ExportXmlFromSnapshot(
        byte[] snapshot,
        HashSet<int> keepLines,
        string outputPath)
    {
        XDocument document;
        using (var stream = new MemoryStream(snapshot, writable: false))
        {
            document = XDocument.Load(stream, LoadOptions.SetLineInfo);
        }

        var candidates = ReceiptFileParser.SelectReceiptElements(document);
        int exported = 0;

        for (int i = 0; i < candidates.Count; i++)
        {
            var element = candidates[i];
            int line = ReceiptFileParser.GetSourceLine(element, i + 1);
            if (keepLines.Contains(line))
            {
                exported++;
            }
            else
            {
                element.Remove();
            }
        }

        document.Save(outputPath);
        return exported;
    }

    // ---------- Резервный экспорт из таблицы SourceRequisites (если исходный файл не сохранён) ----------

    private sealed class FallbackRow
    {
        public int Line { get; init; }
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
    }

    private static List<FallbackRow> LoadFallbackRows(
        CheckControlDbContext db,
        int packageId,
        HashSet<int> keepLines)
    {
        var receipts = db.Receipts.AsNoTracking()
            .Where(r => r.ImportPackageId == packageId && keepLines.Contains(r.SourceRowNumber))
            .Include(r => r.Requisites)
            .OrderBy(r => r.SourceRowNumber)
            .ToList();

        var result = new List<FallbackRow>();
        foreach (var r in receipts)
        {
            var row = new FallbackRow { Line = r.SourceRowNumber };
            foreach (var req in r.Requisites.OrderBy(x => x.OrdinalPosition))
            {
                if (!string.IsNullOrWhiteSpace(req.FieldName))
                    row.Values[req.FieldName] = req.FieldValue ?? string.Empty;
            }
            result.Add(row);
        }

        return result;
    }

    private static int BuildFallbackCsv(List<FallbackRow> rows, string outputPath)
    {
        var headers = rows.SelectMany(r => r.Values.Keys).Distinct(StringComparer.Ordinal).ToList();
        const char delimiter = ';';

        var sb = new StringBuilder();
        sb.AppendLine(string.Join(delimiter, headers.Select(h => EscapeCsvCell(h, delimiter))));
        foreach (var r in rows)
        {
            var line = headers.Select(h => r.Values.TryGetValue(h, out var v) ? EscapeCsvCell(v, delimiter) : string.Empty);
            sb.AppendLine(string.Join(delimiter, line));
        }

        File.WriteAllText(outputPath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        return rows.Count;
    }

    private static int BuildFallbackXlsx(List<FallbackRow> rows, string outputPath)
    {
        var headers = rows.SelectMany(r => r.Values.Keys).Distinct(StringComparer.Ordinal).ToList();

        using var document = SpreadsheetDocument.Create(outputPath, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook();

        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var sheetData = new SheetData();
        worksheetPart.Worksheet = new Worksheet(sheetData);

        var sheets = workbookPart.Workbook.AppendChild(new Sheets());
        sheets.Append(new Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = 1,
            Name = "Ошибки"
        });

        var headerRow = new Row { RowIndex = 1 };
        for (int c = 0; c < headers.Count; c++)
        {
            headerRow.Append(CreateTextCell(ColumnLetter(c + 1) + "1", headers[c]));
        }
        sheetData.Append(headerRow);

        for (int rIdx = 0; rIdx < rows.Count; rIdx++)
        {
            uint excelRow = (uint)(rIdx + 2);
            var row = new Row { RowIndex = excelRow };
            for (int c = 0; c < headers.Count; c++)
            {
                rows[rIdx].Values.TryGetValue(headers[c], out var val);
                row.Append(CreateTextCell(ColumnLetter(c + 1) + excelRow, val ?? string.Empty));
            }
            sheetData.Append(row);
        }

        workbookPart.Workbook.Save();
        return rows.Count;
    }

    private static int BuildFallbackXml(List<FallbackRow> rows, string? sourceName, string outputPath)
    {
        var root = new XElement("Receipts", new XAttribute("source", sourceName ?? "CheckControl"));
        foreach (var r in rows)
        {
            var rec = new XElement("Receipt");
            foreach (var kv in r.Values)
            {
                var safeTag = new string(kv.Key.Where(char.IsLetterOrDigit).ToArray());
                if (string.IsNullOrEmpty(safeTag) || char.IsDigit(safeTag[0])) safeTag = "Field";
                rec.Add(new XElement(safeTag, kv.Value));
            }
            root.Add(rec);
        }

        new XDocument(root).Save(outputPath);
        return rows.Count;
    }

    private static Cell CreateTextCell(string cellRef, string text) =>
        new()
        {
            CellReference = cellRef,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text(text))
        };

    private static string ColumnLetter(int columnNumber)
    {
        var sb = new StringBuilder();
        while (columnNumber > 0)
        {
            int modulo = (columnNumber - 1) % 26;
            sb.Insert(0, (char)('A' + modulo));
            columnNumber = (columnNumber - modulo) / 26;
        }
        return sb.ToString();
    }

    private static string EscapeCsvCell(string? value, char delimiter)
    {
        if (string.IsNullOrEmpty(value)) return string.Empty;
        if (value.Contains(delimiter) || value.Contains('"') || value.Contains('\r') || value.Contains('\n'))
            return $"\"{value.Replace("\"", "\"\"")}\"";
        return value;
    }

    private static string ExtensionFor(FileFormat format) => format switch
    {
        FileFormat.Xlsx => ".xlsx",
        FileFormat.Xml => ".xml",
        _ => ".csv"
    };

    private static string SanitizeFileName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        return new string(name.Where(c => !invalid.Contains(c)).ToArray());
    }
}