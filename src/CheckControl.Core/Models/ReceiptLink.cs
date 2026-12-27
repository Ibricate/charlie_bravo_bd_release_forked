using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using CheckControl.Core.Import;

namespace CheckControl.Core.Models;

/// <summary>
/// Ссылка на чек: адрес из источника (в выгрузке ОФД — ссылка
/// https://lk.platformaofd.ru/web/noauth/cheque/id?...) либо автоматически
/// сформированный URL официальной проверки кассового чека ФНС.
/// </summary>
public static class ReceiptLink
{
    public const string FnsCheckBaseUrl = "https://checkkassacheka.nalog.ru/";

    /// <summary>Синонимы колонки со ссылкой на чек в исходном файле.</summary>
    public static readonly string[] SourceAliases =
    {
        "ReceiptUrl", "CheckUrl", "ReceiptLink", "CheckLink", "Url", "Link",
        "СсылкаНаЧек", "Ссылка на чек", "Ссылка на чек ОФД", "Ссылка", "URL чека", "Адрес чека",
        "Посмотреть чек"
    };

    /// <summary>
    /// Возвращает сохранённую ссылку из источника (ОФД, «Посмотреть чек» и т.п.),
    /// а при её отсутствии — URL проверки чека на сайте ФНС.
    /// </summary>
    public static string Resolve(
        string? sourceUrl,
        string? fiscalDriveNumber,
        long fiscalDocumentNumber,
        string? fiscalSign,
        decimal totalSum,
        DateTime settlementDate,
        OperationType operationType)
    {
        if (!string.IsNullOrWhiteSpace(sourceUrl))
        {
            return sourceUrl.Trim();
        }

        return BuildFnsUrl(
            fiscalDriveNumber, fiscalDocumentNumber, fiscalSign,
            totalSum, settlementDate, operationType);
    }

    /// <summary>
    /// Строит URL проверки чека на сайте ФНС по фискальным реквизитам.
    /// Возвращает пустую строку, если не хватает данных для проверки.
    /// </summary>
    public static string BuildFnsUrl(
        string? fiscalDriveNumber,
        long fiscalDocumentNumber,
        string? fiscalSign,
        decimal totalSum,
        DateTime settlementDate,
        OperationType operationType)
    {
        var fn = (fiscalDriveNumber ?? string.Empty).Trim();
        var fp = (fiscalSign ?? string.Empty).Trim();
        if (fn.Length == 0 || fiscalDocumentNumber <= 0 || fp.Length == 0 || settlementDate == default)
        {
            return string.Empty;
        }

        // «n» — признак расчёта по ФФД (1 приход, 2 возврат прихода, 3 расход, 4 возврат расхода),
        // он не совпадает с порядковыми значениями перечисления OperationType.
        var ffdOperationCode = operationType switch
        {
            OperationType.Income => 1,
            OperationType.IncomeRefund => 2,
            OperationType.Expense => 3,
            OperationType.ExpenseRefund => 4,
            _ => 1
        };

        var query = new Dictionary<string, string>
        {
            ["fn"] = fn,
            ["fd"] = fiscalDocumentNumber.ToString(CultureInfo.InvariantCulture),
            ["fp"] = fp,
            ["s"] = totalSum.ToString("0.00", CultureInfo.InvariantCulture),
            ["t"] = settlementDate.ToString("yyyy-MM-ddTHH:mm:ss", CultureInfo.InvariantCulture),
            ["n"] = ffdOperationCode.ToString(CultureInfo.InvariantCulture)
        };

        var parts = query.Select(kv => $"{kv.Key}={Uri.EscapeDataString(kv.Value)}");
        return FnsCheckBaseUrl + "?" + string.Join("&", parts);
    }

    /// <summary>Извлекает ссылку на чек из исходных полей записи, если она есть.</summary>
    public static string? ExtractFromRow(ParsedRow row)
    {
        if (row.Fields.Count == 0)
        {
            return null;
        }

        var lookup = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var field in row.Fields)
        {
            var key = ReceiptMapper.Normalize(field.Name);
            if (key.Length > 0 && !lookup.ContainsKey(key))
            {
                lookup[key] = field.Value.Trim();
            }
        }

        foreach (var alias in SourceAliases)
        {
            if (lookup.TryGetValue(ReceiptMapper.Normalize(alias), out var value)
                && (value.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                    || value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)))
            {
                return value.Length <= 1000 ? value : value[..1000];
            }
        }

        return null;
    }
}
