using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using charlie_bravo_bd.DataBase;
using CheckControl.Core.Data;
using CheckControl.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace charlie_bravo_bd.Import;

public sealed class DeduplicationSummary
{
    public List<Receipt> UniqueReceipts { get; } = new();
    public List<(Receipt Duplicate, string Reason)> Duplicates { get; } = new();
}

public static class ReceiptDeduplicator
{
    /// <summary>
    /// Строит единый фискальный ключ чека, не зависящий от формата файла (CSV, XLSX, XML).
    /// Приоритет: ФН + ФД + ФП -> РНМ + ФД + ФП -> ФД + ФП + Дата -> ФП + Дата + Сумма.
    /// </summary>
    public static string BuildCanonicalKey(
        string? fnNumber,
        string? rnmNumber,
        long fiscalDocNumber,
        string? fiscalSign,
        DateTime settlementDate,
        decimal totalSum)
    {
        string fn = NormalizeDigits(fnNumber);
        string rnm = NormalizeDigits(rnmNumber);
        string fp = NormalizeDigits(fiscalSign);
        string fd = fiscalDocNumber.ToString(CultureInfo.InvariantCulture);

        // 1. Самый надёжный ключ: Номер ФН + Номер ФД + ФП
        if (!string.IsNullOrEmpty(fn) && fiscalDocNumber > 0 && !string.IsNullOrEmpty(fp))
            return $"FN:{fn}|FD:{fd}|FP:{fp}";

        // 2. Резерв при отсутствии ФН, но наличии РНМ: РНМ + Номер ФД + ФП
        if (!string.IsNullOrEmpty(rnm) && fiscalDocNumber > 0 && !string.IsNullOrEmpty(fp))
            return $"RNM:{rnm}|FD:{fd}|FP:{fp}";

        // 3. Если в файле (например, урезанном XLSX) нет ни ФН, ни РНМ: ФД + ФП + Дата до секунды
        if (fiscalDocNumber > 0 && !string.IsNullOrEmpty(fp))
            return $"FD:{fd}|FP:{fp}|DT:{settlementDate:yyyyMMddHHmmss}";

        // 4. Резервный ключ по фискальному признаку, дате и сумме в копейках
        long kopecks = (long)Math.Round(totalSum * 100m);
        if (!string.IsNullOrEmpty(fp))
            return $"FP:{fp}|DT:{settlementDate:yyyyMMddHHmmss}|SUM:{kopecks}";

        return $"DT:{settlementDate:yyyyMMddHHmmss}|SUM:{kopecks}";
    }

    /// <summary>
    /// Загружает из общей БД SQLite ключи всех уже сохранённых чеков.
    /// </summary>
    public static HashSet<string> LoadExistingDatabaseKeys()
    {
        var keys = new HashSet<string>(StringComparer.Ordinal);

        using var db = new CheckControlDbContext(CommonDatabase.CreateOptions<CheckControlDbContext>());

        var existing = db.Receipts
            .AsNoTracking()
            .Select(r => new
            {
                r.FiscalDriveNumber,
                r.RegistrationNumber,
                r.FiscalDocumentNumber,
                r.FiscalSign,
                r.SettlementDate,
                r.TotalSum
            })
            .ToList();

        foreach (var item in existing)
        {
            foreach (var key in GetAllKeyVariants(
                item.FiscalDriveNumber,
                item.RegistrationNumber,
                item.FiscalDocumentNumber,
                item.FiscalSign,
                item.SettlementDate,
                item.TotalSum))
            {
                keys.Add(key);
            }
        }

        return keys;
    }

    /// <summary>
    /// Фильтрует список чеков: отсекает дубликаты, уже лежащие в БД (из CSV/XLSX/XML),
    /// и повторы внутри одного загружаемого файла.
    /// </summary>
    public static DeduplicationSummary FilterDuplicates(IEnumerable<Receipt> incomingReceipts)
    {
        var summary = new DeduplicationSummary();
        var knownKeys = LoadExistingDatabaseKeys();
        var batchKeys = new HashSet<string>(StringComparer.Ordinal);

        foreach (var receipt in incomingReceipts)
        {
            var variants = GetAllKeyVariants(
                receipt.FiscalDriveNumber,
                receipt.RegistrationNumber,
                receipt.FiscalDocumentNumber,
                receipt.FiscalSign,
                receipt.SettlementDate,
                receipt.TotalSum);

            if (variants.Any(batchKeys.Contains))
            {
                summary.Duplicates.Add((receipt, $"Дубликат внутри файла (ФД №{receipt.FiscalDocumentNumber}, ФП {receipt.FiscalSign})"));
                continue;
            }

            if (variants.Any(knownKeys.Contains))
            {
                summary.Duplicates.Add((receipt, $"Чек уже загружен в БД ранее (ФД №{receipt.FiscalDocumentNumber}, ФП {receipt.FiscalSign})"));
                continue;
            }

            foreach (var key in variants)
            {
                batchKeys.Add(key);
                knownKeys.Add(key);
            }

            summary.UniqueReceipts.Add(receipt);
        }

        return summary;
    }

    private static List<string> GetAllKeyVariants(
        string? fnNumber,
        string? rnmNumber,
        long fiscalDocNumber,
        string? fiscalSign,
        DateTime settlementDate,
        decimal totalSum)
    {
        var variants = new List<string>(3)
        {
            // Основной ключ (с максимумом доступных реквизитов)
            BuildCanonicalKey(fnNumber, rnmNumber, fiscalDocNumber, fiscalSign, settlementDate, totalSum)
        };

        // Вариант без ФН (если в одном формате ФН есть, а в другом только РНМ или дата)
        if (!string.IsNullOrWhiteSpace(fnNumber))
        {
            variants.Add(BuildCanonicalKey(null, rnmNumber, fiscalDocNumber, fiscalSign, settlementDate, totalSum));
        }

        // Вариант без ФН и РНМ (только ФД + ФП + Дата/Сумма для урезанных выгрузок)
        if (!string.IsNullOrWhiteSpace(fnNumber) || !string.IsNullOrWhiteSpace(rnmNumber))
        {
            variants.Add(BuildCanonicalKey(null, null, fiscalDocNumber, fiscalSign, settlementDate, totalSum));
        }

        return variants;
    }

    private static string NormalizeDigits(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        var trimmed = value.Trim().Trim('"', '\'');
        var digitsOnly = new string(trimmed.Where(char.IsDigit).ToArray());
        return digitsOnly.TrimStart('0');
    }
}
