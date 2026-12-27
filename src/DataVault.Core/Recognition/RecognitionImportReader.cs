using DataVault.Core.Models;
using DocumentFormat.OpenXml.Packaging;
using DocumentFormat.OpenXml.Spreadsheet;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace DataVault.Core.Recognition;

/// <summary>Ошибка чтения файла результатов распознавания.</summary>
public sealed class RecognitionImportException : Exception
{
    public RecognitionImportException(string message)
        : base(message)
    {
    }

    public RecognitionImportException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Чтение результатов распознавания из JSON, CSV и XLSX. Поддерживаются как типовые английские
/// имена полей, так и русские названия (ФД, ФПД, ФН, ККТ, ИНН, дата расчёта, сумма и т. д.),
/// а также выгрузки ОФД без строки заголовков.
/// </summary>
public static class RecognitionImportReader
{
    private static readonly string[] DefaultOfd41Headers =
    {
        "Дата/время", "Магазин", "Имя кассы", "Доп. комментарий по кассе",
        "Адрес расчетов (тег 1009)", "РНМ", "Номер ФН", "ФП", "Номер документа",
        "Тип ФД", "Номер смены", "Кассир", "ИНН кассира", "Номер чека за смену",
        "Без НДС", "НДС 0%", "НДС 10%", "НДС 20%", "НДС 10/110", "НДС 20/120",
        "НДС 5%", "НДС 7%", "НДС 5/105", "НДС 7/107", "НДС 22%", "НДС 22/122",
        "Признак расчета", "Наличными", "Электронными", "Предоплата (аванс)",
        "Зачет предоплаты (аванса)", "Постоплата(кредитами)", "Встречными представлениями",
        "Итого", "Тип налогообложения", "ИНН покупателя", "Покупатель",
        "Способ расчёта", "Доп. идентификатор предмета расчета (тег 1191)",
        "Посмотреть чек", "Статус чека в ФНС"
    };

    /// <summary>Читает файл результатов распознавания (JSON, CSV или XLSX).</summary>
    public static RecognitionBatchInput ReadFile(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            throw new ArgumentException("Не задан путь к файлу результатов распознавания.", nameof(path));
        }

        if (!File.Exists(path))
        {
            throw new RecognitionImportException($"Файл не найден: {path}");
        }

        var bytes = File.ReadAllBytes(path);
        var extension = Path.GetExtension(path).ToLowerInvariant();

        RecognitionBatchInput batch;
        if (extension is ".xlsx" or ".xlsm")
        {
            batch = ReadXlsx(bytes, Path.GetFileName(path));
        }
        else
        {
            var text = TextFileDecoder.Decode(bytes).Text;
            var trimmed = text.TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
            var looksJson = trimmed.StartsWith('{') || trimmed.StartsWith('[');
            var looksXml = trimmed.StartsWith('<');

            if (extension == ".json" || (extension is not ".csv" and not ".txt" and not ".tsv" && looksJson))
            {
                batch = ReadJson(text, Path.GetFileName(path));
            }
            else if (looksXml)
            {
                throw new RecognitionImportException(
                    "XML не поддерживается этим модулем: ожидается JSON, CSV или XLSX с выгрузкой чеков.");
            }
            else
            {
                batch = ReadCsv(text, Path.GetFileName(path));
            }
        }

        batch.SourceName = Path.GetFileName(path);
        batch.SourcePath = Path.GetFullPath(path);
        batch.SourceHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        if (batch.RecognizedAt == default)
        {
            batch.RecognizedAt = File.GetLastWriteTime(path);
        }

        return batch;
    }

    /// <summary>Читает JSON-строку с результатами распознавания.</summary>
    public static RecognitionBatchInput ReadJson(string json, string? sourceName = null)
    {
        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json, new JsonDocumentOptions
            {
                AllowTrailingCommas = true,
                CommentHandling = JsonCommentHandling.Skip
            });
        }
        catch (JsonException ex)
        {
            throw new RecognitionImportException("Некорректный JSON результатов распознавания: " + ex.Message, ex);
        }

        using (document)
        {
            var root = document.RootElement;
            var batch = new RecognitionBatchInput
            {
                SourceName = sourceName ?? "Результат распознавания",
                Format = RecognitionSourceFormat.Json,
                RecognizedAt = DateTime.Now
            };

            if (root.ValueKind == JsonValueKind.Array)
            {
                FillRecords(batch, root);
                return batch;
            }

            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new RecognitionImportException(
                    "Корень JSON должен быть объектом с полем records или массивом записей.");
            }

            batch.SourceName = GetString(root, "sourceName", "source", "name") ?? batch.SourceName;
            batch.RecognizerName = GetString(root, "recognizerName", "recognizer", "engine");
            batch.RecognizerVersion = GetString(root, "recognizerVersion", "version");
            batch.Comment = GetString(root, "comment", "description");
            var recognizedAt = GetString(root, "recognizedAt", "recognizedAtUtc", "dateTime");
            if (recognizedAt is not null && RecognitionValueParser.TryParseDate(recognizedAt, out var parsedDate))
            {
                batch.RecognizedAt = parsedDate;
            }

            if (TryGetProperty(root, out var records, "records", "items", "documents", "results") &&
                records.ValueKind == JsonValueKind.Array)
            {
                FillRecords(batch, records);
                return batch;
            }

            var single = ReadRecord(root, 1);
            batch.Records.Add(single);
            return batch;
        }
    }

    /// <summary>Читает CSV-строку с результатами распознавания (поддерживает файлы с шапкой и без шапки).</summary>
    public static RecognitionBatchInput ReadCsv(string csv, string? sourceName = null)
    {
        var parsed = CsvFileReader.Parse(csv);
        if (!parsed.Success)
        {
            throw new RecognitionImportException(parsed.ErrorMessage ?? "Некорректный CSV.");
        }

        if (parsed.Rows.Count == 0)
        {
            throw new RecognitionImportException("CSV не содержит строк с результатами распознавания.");
        }

        var batch = new RecognitionBatchInput
        {
            SourceName = sourceName ?? "Результат распознавания",
            Format = RecognitionSourceFormat.Csv,
            RecognizedAt = DateTime.Now
        };

        var firstRow = parsed.Rows[0].Values
            .Select(v => v.Trim().TrimStart('\uFEFF'))
            .ToList();

        bool hasHeader = firstRow.Count == 0 || !RecognitionValueParser.TryParseDate(firstRow[0], out _);
        var header = hasHeader
            ? firstRow
            : Enumerable.Range(0, firstRow.Count)
                .Select(i => i < DefaultOfd41Headers.Length ? DefaultOfd41Headers[i] : $"Колонка_{i + 1}")
                .ToList();
        int dataStartIndex = hasHeader ? 1 : 0;

        ApplySourceDefaults(batch, header);

        for (var rowIndex = dataStartIndex; rowIndex < parsed.Rows.Count; rowIndex++)
        {
            var row = parsed.Rows[rowIndex];
            if (row.Values.Count > 0 && IsTotalsRow(row.Values[0]))
            {
                continue;
            }

            var draft = new RecognitionDraft
            {
                RecordNumber = hasHeader ? rowIndex : rowIndex + 1,
                SourceFileName = batch.SourceName
            };

            for (var column = 0; column < header.Count; column++)
            {
                var headerName = header[column];
                if (string.IsNullOrWhiteSpace(headerName))
                {
                    continue;
                }

                var value = column < row.Values.Count ? row.Values[column] : null;
                ApplyField(draft, headerName, value);
            }

            if (string.IsNullOrWhiteSpace(draft.SourceFileName))
            {
                draft.SourceFileName = batch.SourceName;
            }

            batch.Records.Add(draft);
        }

        return batch;
    }

    private static RecognitionBatchInput ReadXlsx(byte[] bytes, string sourceName)
    {
        try
        {
            using var stream = new MemoryStream(bytes, writable: false);
            using var document = SpreadsheetDocument.Open(stream, false);

            var workbookPart = document.WorkbookPart;
            var workbook = workbookPart?.Workbook;
            if (workbookPart is null || workbook is null)
            {
                throw new RecognitionImportException("XLSX: не найдено содержимое книги.");
            }

            var sheet = workbook.Descendants<Sheet>().FirstOrDefault();
            if (sheet?.Id?.Value is not { Length: > 0 } relationId
                || workbookPart.GetPartById(relationId) is not WorksheetPart worksheetPart
                || worksheetPart.Worksheet is not { } worksheet
                || worksheet.GetFirstChild<SheetData>() is not { } sheetData)
            {
                throw new RecognitionImportException("XLSX: в книге нет листа с данными.");
            }

            var sharedStrings = workbookPart.SharedStringTablePart?.SharedStringTable?
                .Elements<SharedStringItem>()
                .Select(GetSharedStringText)
                .ToList() ?? new List<string>();
            var stylesheet = workbookPart.WorkbookStylesPart?.Stylesheet;

            var rows = new List<Dictionary<int, string>>();
            foreach (var row in sheetData.Elements<Row>())
            {
                var cells = new Dictionary<int, string>();
                foreach (var cell in row.Elements<Cell>())
                {
                    var column = ColumnIndex(cell.CellReference?.Value);
                    if (column > 0)
                    {
                        cells[column] = CellText(cell, sharedStrings, stylesheet).Trim();
                    }
                }

                if (cells.Values.Any(v => !string.IsNullOrWhiteSpace(v)))
                {
                    rows.Add(cells);
                }
            }

            if (rows.Count == 0)
            {
                throw new RecognitionImportException("XLSX не содержит строк с данными.");
            }

            var headerCells = rows[0];
            var headerColumns = headerCells.Keys.OrderBy(k => k).ToList();
            var headerNames = headerColumns.Select(c => headerCells[c]).ToList();

            var batch = new RecognitionBatchInput
            {
                SourceName = sourceName,
                Format = RecognitionSourceFormat.Xlsx,
                RecognizedAt = DateTime.Now
            };

            ApplySourceDefaults(batch, headerNames);

            for (var rowIndex = 1; rowIndex < rows.Count; rowIndex++)
            {
                var cells = rows[rowIndex];
                if (headerColumns.Count > 0
                    && cells.TryGetValue(headerColumns[0], out var firstCell)
                    && IsTotalsRow(firstCell))
                {
                    continue;
                }

                var draft = new RecognitionDraft
                {
                    RecordNumber = rowIndex,
                    SourceFileName = batch.SourceName
                };

                foreach (var column in headerColumns)
                {
                    var headerName = headerCells[column];
                    if (string.IsNullOrWhiteSpace(headerName))
                    {
                        continue;
                    }

                    cells.TryGetValue(column, out var value);
                    ApplyField(draft, headerName, value);
                }

                batch.Records.Add(draft);
            }

            return batch;
        }
        catch (RecognitionImportException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new RecognitionImportException("Не удалось прочитать XLSX: " + ex.Message, ex);
        }
    }

    private static bool IsTotalsRow(string? firstValue)
    {
        var text = (firstValue ?? string.Empty).Trim().TrimStart('\uFEFF').Trim();
        return text.StartsWith("Итого", StringComparison.OrdinalIgnoreCase);
    }

    private static void ApplyField(RecognitionDraft draft, string headerName, string? value)
    {
        var canonical = FieldAliases.Resolve(headerName);
        if (canonical is not null)
        {
            FieldAliases.Apply(draft, canonical, value is null ? null : value.Trim());
        }
        else if (!string.IsNullOrWhiteSpace(value))
        {
            draft.ExtraFields ??= new Dictionary<string, string?>();
            draft.ExtraFields[headerName.Trim()] = value.Trim();
        }
    }

    /// <summary>
    /// Учитывает особенности источника: в выгрузке ОФД нет колонки ИНН пользователя,
    /// поэтому для неё политика приёма не требует ИНН.
    /// </summary>
    private static void ApplySourceDefaults(RecognitionBatchInput batch, IReadOnlyList<string> headerNames)
    {
        var normalized = headerNames
            .Select(FieldAliases.NormalizeName)
            .Where(n => n.Length > 0)
            .ToHashSet(StringComparer.Ordinal);

        var hasInnColumn = headerNames.Any(h => FieldAliases.Resolve(h) == "inn");
        var looksLikeOfd = normalized.Contains("датавремя")
            && normalized.Contains("итого")
            && (normalized.Contains("типналогообложения") || normalized.Contains("рнм"));

        if (looksLikeOfd && !hasInnColumn)
        {
            batch.RequireInn = false;
        }
    }

    private static string GetSharedStringText(SharedStringItem item)
    {
        if (item.Text is not null)
        {
            return item.Text.Text ?? string.Empty;
        }

        return string.Concat(item.Elements<Run>().Select(run => run.Text?.Text ?? string.Empty));
    }

    private static string CellText(Cell cell, IReadOnlyList<string> sharedStrings, Stylesheet? stylesheet)
    {
        var value = cell.CellValue?.InnerText ?? string.Empty;

        if (cell.DataType is not null)
        {
            if (cell.DataType.Value == CellValues.SharedString)
            {
                return int.TryParse(value, out var i) && i >= 0 && i < sharedStrings.Count
                    ? sharedStrings[i]
                    : string.Empty;
            }

            if (cell.DataType.Value == CellValues.InlineString)
            {
                return cell.InlineString?.Text?.Text ?? value;
            }

            if (cell.DataType.Value == CellValues.Boolean)
            {
                return value == "1" ? "TRUE" : "FALSE";
            }

            if (decimal.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var dec)
                && dec >= 0 && dec == Math.Truncate(dec))
            {
                return dec.ToString("F0", CultureInfo.InvariantCulture);
            }

            return value;
        }

        if (cell.StyleIndex is not null
            && IsDateFormat(stylesheet, cell.StyleIndex.Value)
            && double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var oaDate)
            && oaDate is > 0 and < 2958466)
        {
            return DateTime.FromOADate(oaDate).ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture);
        }

        return value;
    }

    private static bool IsDateFormat(Stylesheet? stylesheet, uint styleIndex)
    {
        var cellFormats = stylesheet?.CellFormats;
        if (cellFormats is null || styleIndex >= cellFormats.Count?.Value)
        {
            return false;
        }

        if (cellFormats.ElementAt((int)styleIndex) is not CellFormat cellFormat || cellFormat.NumberFormatId is null)
        {
            return false;
        }

        var numFmtId = cellFormat.NumberFormatId.Value;
        if ((numFmtId >= 14 && numFmtId <= 22) || (numFmtId >= 45 && numFmtId <= 47))
        {
            return true;
        }

        var numberingFormat = stylesheet?.NumberingFormats?
            .Elements<NumberingFormat>()
            .FirstOrDefault(nf => nf.NumberFormatId?.Value == numFmtId);
        var code = numberingFormat?.FormatCode?.Value;
        if (string.IsNullOrWhiteSpace(code))
        {
            return false;
        }

        var lower = code.ToLowerInvariant();
        return lower.Contains('y') || lower.Contains('d') || lower.Contains('h');
    }

    private static int ColumnIndex(string? reference)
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

    private static void FillRecords(RecognitionBatchInput batch, JsonElement array)
    {
        var index = 1;
        foreach (var element in array.EnumerateArray())
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                batch.Records.Add(ReadRecord(element, index));
            }

            index++;
        }
    }

    private static RecognitionDraft ReadRecord(JsonElement element, int fallbackNumber)
    {
        var draft = new RecognitionDraft { RecordNumber = fallbackNumber };
        var rawText = element.GetRawText();

        foreach (var property in element.EnumerateObject())
        {
            var value = ValueToText(property.Value);
            var canonical = FieldAliases.Resolve(property.Name);
            if (canonical is not null)
            {
                FieldAliases.Apply(draft, canonical, value);
            }
            else
            {
                draft.ExtraFields ??= new Dictionary<string, string?>();
                draft.ExtraFields[property.Name] = value;
            }
        }

        if (draft.RecordNumber <= 0)
        {
            draft.RecordNumber = fallbackNumber;
        }

        draft.RawPayload ??= rawText;
        return draft;
    }

    private static string? ValueToText(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Object or JsonValueKind.Array => value.GetRawText(),
        _ => value.GetRawText()
    };

    private static string? GetString(JsonElement obj, params string[] names)
    {
        foreach (var name in names)
        {
            if (TryGetProperty(obj, out var value, name) && value.ValueKind == JsonValueKind.String)
            {
                return value.GetString();
            }
        }

        return null;
    }

    private static bool TryGetProperty(JsonElement obj, out JsonElement value, params string[] names)
    {
        foreach (var property in obj.EnumerateObject())
        {
            foreach (var name in names)
            {
                if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                {
                    value = property.Value;
                    return true;
                }
            }
        }

        value = default;
        return false;
    }
}