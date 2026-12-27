using System.Text;
using System.Xml;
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
/// Экспорт только чеков с ошибками.
/// <para>
/// Для каждого пакета импорта, в котором есть ошибочные строки, формируется копия
/// исходного импортного документа (XLSX / XML / CSV), в которой оставлены заголовок
/// и только ошибочные строки. Строки не пересобираются по полям, а берутся из
/// сохранённого снимка исходного файла как есть, поэтому сохраняются все поля
/// импортного чека и всё оформление документа: стили ячеек, шрифты, заливка,
/// границы, числовые форматы, ширины колонок, объединения ячеек, закрепление
/// области, автофильтр, колонтитулы, параметры печати и т. п.
/// </para>
/// <para>
/// Критерий «чек с ошибками» по умолчанию: строка со статусом
/// <see cref="RowStatus.Error"/> (не прошла разбор и не стала чеком) либо чек
/// с <see cref="ValidationStatus.Error"/>. Дополнительно через
/// <see cref="ErrorExportOptions"/> можно включить предупреждения (чеки с замечаниями)
/// и дубликаты (повторные чеки).
/// </para>
/// </summary>
public sealed class ErrorReceiptExportService
{
    private readonly IDbContextFactory<CheckControlDbContext> _factory;

    public ErrorReceiptExportService(IDbContextFactory<CheckControlDbContext> factory)
    {
        _factory = factory;
    }

    /// <summary>Экспорт чеков с ошибками одного пакета в фоне.</summary>
    public Task<ErrorExportResult> ExportPackageAsync(
        int packageId,
        string outputPath,
        ErrorExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ExportPackage(packageId, outputPath, options, cancellationToken), cancellationToken);
    }

    /// <summary>Экспорт чеков с ошибками всех пакетов в папку (по файлу на пакет) в фоне.</summary>
    public Task<ErrorExportResult> ExportAllAsync(
        string outputDirectory,
        ErrorExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        return Task.Run(() => ExportAll(outputDirectory, options, cancellationToken), cancellationToken);
    }

    /// <summary>Синхронный экспорт чеков с ошибками одного пакета в указанный файл.</summary>
    public ErrorExportResult ExportPackage(
        int packageId,
        string outputPath,
        ErrorExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputPath))
        {
            throw new ArgumentException("Не указан путь для сохранения файла.", nameof(outputPath));
        }

        var result = new ErrorExportResult();
        result.Packages.Add(ExportSingle(packageId, outputPath, options ?? new ErrorExportOptions(), cancellationToken));
        return result;
    }

    /// <summary>Синхронный экспорт чеков с ошибками всех пакетов в указанную папку.</summary>
    public ErrorExportResult ExportAll(
        string outputDirectory,
        ErrorExportOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            throw new ArgumentException("Не указана папка для сохранения файлов.", nameof(outputDirectory));
        }

        Directory.CreateDirectory(outputDirectory);
        var opts = options ?? new ErrorExportOptions();
        var result = new ErrorExportResult();

        using var db = _factory.CreateDbContext();
        var packages = db.Packages.AsNoTracking().OrderBy(p => p.Id).ToList();
        foreach (var package in packages)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var plan = BuildPlan(db, package, opts);
            if (!plan.IsFileLevelError && plan.KeepLines.Count == 0)
            {
                continue;
            }

            var extension = ExtensionFor(package.Format);
            var baseName = SanitizeFileName(Path.GetFileNameWithoutExtension(package.FileName));
            if (string.IsNullOrWhiteSpace(baseName))
            {
                baseName = "package";
            }

            var outputPath = Path.Combine(outputDirectory, $"{baseName}_errors_p{package.Id}{extension}");
            result.Packages.Add(ExportSingle(package.Id, outputPath, opts, cancellationToken));
        }

        return result;
    }

    // ---------- Планирование экспорта ----------

    private sealed class ExportPlan
    {
        public HashSet<int> ErrorLines { get; } = new();

        public HashSet<int> WarningLines { get; } = new();

        public HashSet<int> DuplicateLines { get; } = new();

        public HashSet<int> KeepLines { get; } = new();

        public bool IsFileLevelError { get; set; }
    }

    private static ExportPlan BuildPlan(CheckControlDbContext db, ImportPackage package, ErrorExportOptions options)
    {
        var plan = new ExportPlan();

        var logs = db.RowLogs.AsNoTracking()
            .Where(l => l.ImportPackageId == package.Id)
            .ToList();

        var receipts = db.Receipts.AsNoTracking()
            .Where(r => r.ImportPackageId == package.Id)
            .Select(r => new { r.SourceRowNumber, r.ValidationStatus })
            .ToList();

        var receiptLines = receipts.Select(r => r.SourceRowNumber).ToHashSet();

        foreach (var log in logs)
        {
            if (log.SourceLine <= 0)
            {
                // Файл не разобран целиком — выгружаем исходную копию без изменений.
                if (log.Status == RowStatus.Error)
                {
                    plan.IsFileLevelError = true;
                }

                continue;
            }

            if (log.Status == RowStatus.Error)
            {
                plan.ErrorLines.Add(log.SourceLine);
            }
            else if (log.Status == RowStatus.Warning)
            {
                if (receiptLines.Contains(log.SourceLine))
                {
                    plan.WarningLines.Add(log.SourceLine);
                }
                else
                {
                    plan.DuplicateLines.Add(log.SourceLine);
                }
            }
        }

        // На случай, если у принятого чека выставлен статус проверки «Ошибка» или «Предупреждение».
        foreach (var receipt in receipts)
        {
            if (receipt.SourceRowNumber <= 0)
            {
                continue;
            }

            if (receipt.ValidationStatus == ValidationStatus.Error)
            {
                plan.ErrorLines.Add(receipt.SourceRowNumber);
            }
            else if (receipt.ValidationStatus == ValidationStatus.Warning)
            {
                plan.WarningLines.Add(receipt.SourceRowNumber);
            }
        }

        plan.KeepLines.UnionWith(plan.ErrorLines);
        if (options.IncludeWarnings)
        {
            plan.KeepLines.UnionWith(plan.WarningLines);
        }

        if (options.IncludeDuplicates)
        {
            plan.KeepLines.UnionWith(plan.DuplicateLines);
        }

        return plan;
    }

    // ---------- Экспорт одного пакета ----------

    private ErrorExportPackageResult ExportSingle(
        int packageId,
        string outputPath,
        ErrorExportOptions options,
        CancellationToken cancellationToken)
    {
        using var db = _factory.CreateDbContext();
        var package = db.Packages.AsNoTracking().FirstOrDefault(p => p.Id == packageId)
            ?? throw new InvalidOperationException($"Пакет импорта №{packageId} не найден.");

        var plan = BuildPlan(db, package, options);
        var result = new ErrorExportPackageResult
        {
            PackageId = package.Id,
            PackageName = package.FileName,
            Format = package.Format,
            ErrorRows = plan.ErrorLines.Count,
            WarningRows = plan.WarningLines.Count,
            DuplicateRows = plan.DuplicateLines.Count
        };

        if (!plan.IsFileLevelError && plan.KeepLines.Count == 0)
        {
            result.Message = plan.ErrorLines.Count == 0 && (plan.WarningLines.Count > 0 || plan.DuplicateLines.Count > 0)
                ? "Ошибок в пакете нет. Есть предупреждения или дубликаты — включите их в параметрах экспорта."
                : "В пакете нет чеков с ошибками.";
            return result;
        }

        var directory = Path.GetDirectoryName(Path.GetFullPath(outputPath));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var source = db.ImportSourceFiles.AsNoTracking()
            .FirstOrDefault(s => s.ImportPackageId == package.Id);

        if (plan.IsFileLevelError)
        {
            if (source?.Content is { Length: > 0 } original)
            {
                File.WriteAllBytes(outputPath, original);
                result.OutputPath = outputPath;
                result.IsOriginalCopy = true;
                result.Message = $"Файл «{package.FileName}» не был разобран при импорте — выгружена исходная копия файла без изменений.";
                return result;
            }

            result.Message = "Файл не был разобран, а сохранённая копия исходного файла отсутствует.";
            return result;
        }

        int exported;
        if (source?.Content is { Length: > 0 } snapshot)
        {
            cancellationToken.ThrowIfCancellationRequested();
            exported = package.Format switch
            {
                FileFormat.Xlsx => ExportXlsxFromSnapshot(snapshot, plan.KeepLines, outputPath, cancellationToken),
                FileFormat.Xml => ExportXmlFromSnapshot(snapshot, plan.KeepLines, outputPath),
                _ => ExportCsvFromSnapshot(snapshot, plan.KeepLines, outputPath)
            };
        }
        else
        {
            // Старые пакеты, импортированные до появления снимков файла: собираем документ
            // по сохранённым «сырым» полям строк (RowLogs.RawFieldsJson / SourceRequisites).
            var rows = LoadFallbackRows(db, package.Id, plan.KeepLines);
            if (rows.Count == 0)
            {
                result.Message = "Не удалось восстановить поля строк: снимок исходного файла отсутствует, а поля строк не сохранились. Переимпортируйте файл.";
                return result;
            }

            exported = package.Format switch
            {
                FileFormat.Xlsx => BuildFallbackXlsx(rows, outputPath),
                FileFormat.Xml => BuildFallbackXml(rows, package.SourceName, outputPath),
                _ => BuildFallbackCsv(rows, outputPath)
            };
            result.UsedFallback = true;
        }

        result.OutputPath = outputPath;
        result.ExportedRows = exported;
        result.Message =
            $"Экспортировано строк: {exported} из пакета «{package.FileName}» " +
            $"(формат {DisplayText.Format(package.Format)}; " +
            (result.UsedFallback
                ? "снимок исходного файла отсутствует — документ сформирован заново по полям строк"
                : "все поля и оформление исходного документа сохранены") +
            ")." +
            (plan.KeepLines.Count != exported ? $" Строк в выборке: {plan.KeepLines.Count}." : string.Empty);

        return result;
    }

    // ---------- XLSX: копия исходной книги без лишних строк ----------

    private static int ExportXlsxFromSnapshot(
        byte[] bytes,
        HashSet<int> keepLines,
        string outputPath,
        CancellationToken cancellationToken)
    {
        using var stream = new MemoryStream();
        stream.Write(bytes, 0, bytes.Length);
        stream.Position = 0;
        var exported = 0;

        using (var document = SpreadsheetDocument.Open(stream, true))
        {
            var workbookPart = document.WorkbookPart
                ?? throw new InvalidOperationException("В исходном файле XLSX не найдена книга.");
            var sheet = workbookPart.Workbook?.Descendants<Sheet>().FirstOrDefault()
                ?? throw new InvalidOperationException("В исходной книге XLSX нет листов.");
            var relationId = sheet.Id?.Value
                ?? throw new InvalidOperationException("Лист XLSX не содержит ссылки на данные.");
            var worksheetPart = (WorksheetPart)workbookPart.GetPartById(relationId);
            var worksheet = worksheetPart.Worksheet
                ?? throw new InvalidOperationException("Лист XLSX пуст.");
            var sheetData = worksheet.GetFirstChild<SheetData>()
                ?? throw new InvalidOperationException("Лист XLSX пуст.");

            var rows = sheetData.Elements<Row>().ToList();
            var kept = new List<(Row Row, int Number)>();
            var keptNumbers = new HashSet<int>();

            for (var i = 0; i < rows.Count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                var row = rows[i];
                var rowNumber = (int)(row.RowIndex?.Value ?? (uint)(i + 1));

                // Первая строка листа — заголовок (так же её читает XlsxFileParser).
                if (i == 0 || keepLines.Contains(rowNumber))
                {
                    kept.Add((row, rowNumber));
                    keptNumbers.Add(rowNumber);
                    if (i > 0)
                    {
                        exported++;
                    }
                }
                else
                {
                    // Удаляем только элемент строки: остальные строки остаются в книге
                    // ровно такими, какими были в исходном документе (стили, типы, значения).
                    row.Remove();
                }
            }

            RemoveBrokenMergeCells(worksheet, keptNumbers);
            UpdateDimension(worksheet, kept, keptNumbers);
            UpdateAutoFilter(worksheet, keptNumbers);
            worksheet.Save();
        }

        File.WriteAllBytes(outputPath, stream.ToArray());
        return exported;
    }

    private static void RemoveBrokenMergeCells(Worksheet worksheet, HashSet<int> keptNumbers)
    {
        var mergeCells = worksheet.GetFirstChild<MergeCells>();
        if (mergeCells is null)
        {
            return;
        }

        foreach (var mergeCell in mergeCells.Elements<MergeCell>().ToList())
        {
            var reference = mergeCell.Reference?.Value;
            if (string.IsNullOrWhiteSpace(reference) || !RangeOnlyKeptRows(reference, keptNumbers))
            {
                mergeCell.Remove();
            }
        }

        var remaining = mergeCells.Elements<MergeCell>().ToList();
        if (remaining.Count == 0)
        {
            mergeCells.Remove();
        }
        else
        {
            mergeCells.Count = (uint)remaining.Count;
        }
    }

    private static bool RangeOnlyKeptRows(string reference, HashSet<int> keptNumbers)
    {
        var parts = reference.Split(':');
        var startRow = ParseRowIndex(parts[0]);
        var endRow = parts.Length > 1 ? ParseRowIndex(parts[1]) : startRow;
        if (startRow <= 0)
        {
            return true;
        }

        if (endRow <= 0)
        {
            endRow = startRow;
        }

        if (endRow < startRow)
        {
            (startRow, endRow) = (endRow, startRow);
        }

        for (var row = startRow; row <= endRow; row++)
        {
            if (!keptNumbers.Contains(row))
            {
                return false;
            }
        }

        return true;
    }

    private static void UpdateDimension(
        Worksheet worksheet,
        List<(Row Row, int Number)> kept,
        HashSet<int> keptNumbers)
    {
        var dimension = worksheet.GetFirstChild<SheetDimension>();
        if (dimension is null || kept.Count == 0)
        {
            return;
        }

        var maxColumn = 1;
        foreach (var (row, _) in kept)
        {
            foreach (var cell in row.Elements<Cell>())
            {
                maxColumn = Math.Max(maxColumn, ParseColumnIndex(cell.CellReference?.Value));
            }
        }

        dimension.Reference = $"{ColumnName(1)}{keptNumbers.Min()}:{ColumnName(maxColumn)}{keptNumbers.Max()}";
    }

    private static void UpdateAutoFilter(Worksheet worksheet, HashSet<int> keptNumbers)
    {
        var autoFilter = worksheet.GetFirstChild<AutoFilter>();
        var reference = autoFilter?.Reference?.Value;
        if (autoFilter is null || string.IsNullOrWhiteSpace(reference) || keptNumbers.Count == 0)
        {
            return;
        }

        var parts = reference.Split(':');
        var firstCell = parts[0];
        var lastCell = parts.Length > 1 ? parts[1] : parts[0];
        var firstColumn = ParseColumnIndex(firstCell);
        var lastColumn = ParseColumnIndex(lastCell);
        var firstRow = ParseRowIndex(firstCell);
        var lastRow = ParseRowIndex(lastCell);

        if (firstColumn <= 0)
        {
            firstColumn = 1;
        }

        if (lastColumn <= 0)
        {
            lastColumn = firstColumn;
        }

        if (firstRow <= 0 || !keptNumbers.Contains(firstRow))
        {
            firstRow = keptNumbers.Min();
        }

        // Автофильтр должен охватывать только оставшиеся строки — от шапки до последней выгруженной строки.
        lastRow = keptNumbers.Max();

        autoFilter.Reference = $"{ColumnName(firstColumn)}{firstRow}:{ColumnName(lastColumn)}{lastRow}";
    }

    // ---------- XML: копия исходного документа без лишних <Receipt> ----------

    private static int ExportXmlFromSnapshot(byte[] bytes, HashSet<int> keepLines, string outputPath)
    {
        XDocument document;
        using (var stream = new MemoryStream(bytes))
        {
            document = XDocument.Load(stream, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
        }

        var elements = ReceiptFileParser.SelectReceiptElements(document);
        var exported = 0;

        for (var i = 0; i < elements.Count; i++)
        {
            var line = ReceiptFileParser.GetSourceLine(elements[i], i + 1);
            if (keepLines.Contains(line))
            {
                exported++;
                continue;
            }

            var previous = elements[i].PreviousNode;
            elements[i].Remove();
            if (previous is XText text && string.IsNullOrWhiteSpace(text.Value))
            {
                // Убираем отступ удалённой строки, чтобы не копить пустые строки.
                text.Remove();
            }
        }

        document.Save(outputPath, SaveOptions.DisableFormatting);
        return exported;
    }

    // ---------- CSV: исходная шапка и только ошибочные строки ----------

    private static int ExportCsvFromSnapshot(byte[] bytes, HashSet<int> keepLines, string outputPath)
    {
        var text = ReceiptFileParser.DecodeText(bytes, out var encoding, out var preamble);
        var delimiter = CsvTokenizer.DetectDelimiter(text);
        var rows = CsvTokenizer.Parse(text, delimiter);
        var builder = new StringBuilder();
        var exported = 0;

        if (rows.Count > 0)
        {
            var header = rows[0].Select(h => h.Trim().TrimStart('\uFEFF'));
            builder.Append(string.Join(delimiter, header.Select(h => EscapeCsv(h, delimiter)))).Append("\r\n");
        }

        for (var rowIndex = 1; rowIndex < rows.Count; rowIndex++)
        {
            var sourceLine = rowIndex + 1;
            if (!keepLines.Contains(sourceLine))
            {
                continue;
            }

            builder.Append(string.Join(delimiter, rows[rowIndex].Select(value => EscapeCsv(value, delimiter)))).Append("\r\n");
            exported++;
        }

        using var stream = File.Create(outputPath);
        if (preamble.Length > 0)
        {
            stream.Write(preamble, 0, preamble.Length);
        }

        var body = encoding.GetBytes(builder.ToString());
        stream.Write(body, 0, body.Length);
        return exported;
    }

    private static string EscapeCsv(string? value, char delimiter)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        var mustQuote = value.IndexOfAny(new[] { delimiter, '"', '\r', '\n' }) >= 0
                        || char.IsWhiteSpace(value[0])
                        || char.IsWhiteSpace(value[^1]);
        return mustQuote ? "\"" + value.Replace("\"", "\"\"") + "\"" : value;
    }

    // ---------- Резервный режим: снимка файла нет, собираем документ по полям строк ----------

    private static List<(int Line, List<RawField> Fields)> LoadFallbackRows(
        CheckControlDbContext db,
        int packageId,
        HashSet<int> keepLines)
    {
        var rows = new List<(int Line, List<RawField> Fields)>();

        var logs = db.RowLogs.AsNoTracking()
            .Where(l => l.ImportPackageId == packageId && keepLines.Contains(l.SourceLine))
            .OrderBy(l => l.SourceLine)
            .ToList();

        foreach (var log in logs)
        {
            var fields = RawFieldsCodec.Deserialize(log.RawFieldsJson);
            if (fields.Count > 0)
            {
                rows.Add((log.SourceLine, fields));
            }
        }

        // Для принятых чеков с замечаниями (например, старые пакеты без RawFieldsJson)
        // поля можно восстановить из таблицы исходных реквизитов.
        var found = rows.Select(r => r.Line).ToHashSet();
        var missing = keepLines.Where(line => !found.Contains(line)).ToList();
        if (missing.Count > 0)
        {
            var requisites = (from s in db.SourceRequisites.AsNoTracking()
                              join r in db.Receipts.AsNoTracking() on s.ReceiptId equals r.Id
                              where r.ImportPackageId == packageId && missing.Contains(r.SourceRowNumber)
                              orderby r.SourceRowNumber, s.OrdinalPosition
                              select new { r.SourceRowNumber, s.FieldName, s.FieldValue }).ToList();

            foreach (var group in requisites.GroupBy(x => x.SourceRowNumber).OrderBy(g => g.Key))
            {
                var fields = group
                    .Select(x => new RawField(x.FieldName, x.FieldValue ?? string.Empty))
                    .ToList();
                if (fields.Count > 0)
                {
                    rows.Add((group.Key, fields));
                }
            }
        }

        return rows.OrderBy(r => r.Line).ToList();
    }

    private static List<string> CollectColumns(IReadOnlyList<(int Line, List<RawField> Fields)> rows)
    {
        var columns = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var row in rows)
        {
            foreach (var field in row.Fields)
            {
                if (!string.IsNullOrWhiteSpace(field.Name) && seen.Add(field.Name))
                {
                    columns.Add(field.Name);
                }
            }
        }

        return columns;
    }

    private static Dictionary<string, string> ToFieldMap(List<RawField> fields)
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in fields)
        {
            map.TryAdd(field.Name, field.Value);
        }

        return map;
    }

    private static int BuildFallbackXlsx(IReadOnlyList<(int Line, List<RawField> Fields)> rows, string outputPath)
    {
        var columns = CollectColumns(rows);

        using var document = SpreadsheetDocument.Create(outputPath, SpreadsheetDocumentType.Workbook);
        var workbookPart = document.AddWorkbookPart();
        workbookPart.Workbook = new Workbook();

        var worksheetPart = workbookPart.AddNewPart<WorksheetPart>();
        var sheetData = new SheetData();

        var headerRow = new Row { RowIndex = 1 };
        for (var c = 0; c < columns.Count; c++)
        {
            headerRow.Append(CreateTextCell(ColumnName(c + 1) + "1", columns[c], 1u));
        }

        sheetData.Append(headerRow);

        for (var r = 0; r < rows.Count; r++)
        {
            var map = ToFieldMap(rows[r].Fields);
            var row = new Row { RowIndex = (uint)(r + 2) };
            for (var c = 0; c < columns.Count; c++)
            {
                map.TryGetValue(columns[c], out var value);
                row.Append(CreateTextCell(ColumnName(c + 1) + (r + 2), value ?? string.Empty, 2u));
            }

            sheetData.Append(row);
        }

        var columnsElement = new Columns();
        for (var c = 0; c < columns.Count; c++)
        {
            columnsElement.Append(new Column
            {
                Min = (uint)(c + 1),
                Max = (uint)(c + 1),
                Width = Math.Min(48, Math.Max(12, columns[c].Length + 4)),
                CustomWidth = true
            });
        }

        var worksheet = new Worksheet();
        worksheet.Append(new SheetViews(new SheetView(
            new Pane
            {
                VerticalSplit = 1,
                TopLeftCell = "A2",
                ActivePane = PaneValues.BottomLeft,
                State = PaneStateValues.Frozen
            })
        {
            WorkbookViewId = 0
        }));
        worksheet.Append(columnsElement);
        worksheet.Append(sheetData);
        worksheetPart.Worksheet = worksheet;

        var stylesPart = workbookPart.AddNewPart<WorkbookStylesPart>();
        stylesPart.Stylesheet = CreateFallbackStylesheet();
        stylesPart.Stylesheet.Save();

        var sheets = workbookPart.Workbook.AppendChild(new Sheets());
        sheets.Append(new Sheet
        {
            Id = workbookPart.GetIdOfPart(worksheetPart),
            SheetId = 1,
            Name = "Чеки с ошибками"
        });
        workbookPart.Workbook.Save();

        return rows.Count;
    }

    private static Cell CreateTextCell(string reference, string value, uint styleIndex)
    {
        return new Cell
        {
            CellReference = reference,
            StyleIndex = styleIndex,
            DataType = CellValues.InlineString,
            InlineString = new InlineString(new Text
            {
                Text = value,
                Space = SpaceProcessingModeValues.Preserve
            })
        };
    }

    private static Stylesheet CreateFallbackStylesheet()
    {
        return new Stylesheet(
            new Fonts(
                new Font(new FontSize { Val = 11 }, new FontName { Val = "Calibri" }),
                new Font(new Bold(), new FontSize { Val = 11 }, new Color { Rgb = "FFFFFFFF" }, new FontName { Val = "Calibri" }))
            {
                Count = 2
            },
            new Fills(
                new Fill(new PatternFill { PatternType = PatternValues.None }),
                new Fill(new PatternFill { PatternType = PatternValues.Gray125 }),
                new Fill(new PatternFill(
                    new ForegroundColor { Rgb = "FF1F4E79" },
                    new BackgroundColor { Indexed = 64 })
                {
                    PatternType = PatternValues.Solid
                }))
            {
                Count = 3
            },
            new Borders(
                new Border(),
                new Border(
                    new LeftBorder { Style = BorderStyleValues.Thin },
                    new RightBorder { Style = BorderStyleValues.Thin },
                    new TopBorder { Style = BorderStyleValues.Thin },
                    new BottomBorder { Style = BorderStyleValues.Thin },
                    new DiagonalBorder()))
            {
                Count = 2
            },
            new CellFormats(
                new CellFormat { NumberFormatId = 0, FontId = 0, FillId = 0, BorderId = 0, ApplyFont = true, ApplyFill = true, ApplyBorder = true },
                new CellFormat
                {
                    NumberFormatId = 0,
                    FontId = 1,
                    FillId = 2,
                    BorderId = 1,
                    ApplyFont = true,
                    ApplyFill = true,
                    ApplyBorder = true,
                    ApplyAlignment = true,
                    Alignment = new Alignment
                    {
                        Horizontal = HorizontalAlignmentValues.Center,
                        Vertical = VerticalAlignmentValues.Center,
                        WrapText = true
                    }
                },
                new CellFormat
                {
                    NumberFormatId = 0,
                    FontId = 0,
                    FillId = 0,
                    BorderId = 1,
                    ApplyFont = true,
                    ApplyFill = true,
                    ApplyBorder = true
                })
            {
                Count = 3
            });
    }

    private static int BuildFallbackXml(
        IReadOnlyList<(int Line, List<RawField> Fields)> rows,
        string sourceName,
        string outputPath)
    {
        var columns = CollectColumns(rows);
        var root = new XElement("Receipts", new XAttribute("source", string.IsNullOrWhiteSpace(sourceName) ? "CheckControl" : sourceName));

        foreach (var row in rows)
        {
            var map = ToFieldMap(row.Fields);
            var receipt = new XElement("Receipt");
            foreach (var column in columns)
            {
                map.TryGetValue(column, out var value);
                receipt.Add(new XElement(SafeXmlName(column), value ?? string.Empty));
            }

            root.Add(receipt);
        }

        new XDocument(new XDeclaration("1.0", "utf-8", null), root).Save(outputPath);
        return rows.Count;
    }

    private static string SafeXmlName(string name)
    {
        var chars = name.Select(ch => char.IsLetterOrDigit(ch) || ch is '_' or '-' or '.' ? ch : '_').ToArray();
        var result = new string(chars);
        if (result.Length == 0)
        {
            return "Field";
        }

        if (!(char.IsLetter(result[0]) || result[0] == '_'))
        {
            result = "_" + result;
        }

        return result;
    }

    private static int BuildFallbackCsv(IReadOnlyList<(int Line, List<RawField> Fields)> rows, string outputPath)
    {
        var columns = CollectColumns(rows);
        const char delimiter = ';';
        var builder = new StringBuilder();
        builder.Append(string.Join(delimiter, columns.Select(c => EscapeCsv(c, delimiter)))).Append("\r\n");

        foreach (var row in rows)
        {
            var map = ToFieldMap(row.Fields);
            var values = new List<string>(columns.Count);
            foreach (var column in columns)
            {
                map.TryGetValue(column, out var value);
                values.Add(EscapeCsv(value ?? string.Empty, delimiter));
            }

            builder.Append(string.Join(delimiter, values)).Append("\r\n");
        }

        File.WriteAllText(outputPath, builder.ToString(), new UTF8Encoding(true));
        return rows.Count;
    }

    // ---------- Вспомогательные методы ----------

    private static string ExtensionFor(FileFormat format) => format switch
    {
        FileFormat.Xlsx => ".xlsx",
        FileFormat.Xml => ".xml",
        _ => ".csv"
    };

    private static string SanitizeFileName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return string.Empty;
        }

        var invalid = Path.GetInvalidFileNameChars();
        var chars = name.Trim().Select(ch => invalid.Contains(ch) ? '_' : ch).ToArray();
        return new string(chars);
    }

    private static string ColumnName(int index)
    {
        var builder = new StringBuilder();
        while (index > 0)
        {
            var remainder = (index - 1) % 26;
            builder.Insert(0, (char)('A' + remainder));
            index = (index - 1) / 26;
        }

        return builder.ToString();
    }

    private static int ParseColumnIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return 0;
        }

        var index = 0;
        foreach (var ch in reference)
        {
            if (ch is >= 'A' and <= 'Z')
            {
                index = index * 26 + (ch - 'A' + 1);
            }
            else if (ch is >= 'a' and <= 'z')
            {
                index = index * 26 + (ch - 'a' + 1);
            }
            else
            {
                break;
            }
        }

        return index;
    }

    private static int ParseRowIndex(string? reference)
    {
        if (string.IsNullOrEmpty(reference))
        {
            return 0;
        }

        var value = 0;
        var hasDigit = false;
        foreach (var ch in reference)
        {
            if (ch is >= '0' and <= '9')
            {
                value = value * 10 + (ch - '0');
                hasDigit = true;
            }
        }

        return hasDigit ? value : 0;
    }
}
