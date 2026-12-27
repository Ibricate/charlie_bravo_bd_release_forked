using System;
using System.Collections.Generic;
using System.Linq;
using charlie_bravo_bd.DataBase;
using CheckControl.Core.Data;
using CheckControl.Core.Import;
using CheckControl.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace charlie_bravo_bd.Import;

public sealed class DeduplicationSummary
{
    public List<Receipt> UniqueReceipts { get; } = new();
    public List<(Receipt Duplicate, string Reason)> Duplicates { get; } = new();
}

/// <summary>
/// Вспомогательная фильтрация дублей по единому каноническому ключу
/// <see cref="ReceiptMapper.BuildCheckUid"/> (одинаковому для CSV/XLSX/XML).
/// </summary>
public static class ReceiptDeduplicator
{
    /// <summary>
    /// Канонический ключ дубля. Делегирует в <see cref="ReceiptMapper.BuildCheckUid"/>,
    /// чтобы ключ импорта и ключ проверки совпадали.
    /// </summary>
    public static string BuildCanonicalKey(
        string? fnNumber,
        string? rnmNumber,
        long fiscalDocNumber,
        string? fiscalSign,
        DateTime settlementDate,
        decimal totalSum)
    {
        _ = rnmNumber;
        return ReceiptMapper.BuildCheckUid(
            fnNumber,
            fiscalDocNumber,
            fiscalSign,
            taxpayerInn: null,
            settlementDate,
            totalSum,
            OperationType.Income);
    }

    /// <summary>Загружает канонические ключи всех сохранённых чеков из общей БД.</summary>
    public static HashSet<string> LoadExistingDatabaseKeys()
    {
        using var db = new CheckControlDbContext(CommonDatabase.CreateOptions<CheckControlDbContext>());
        return db.Receipts.AsNoTracking()
            .Select(r => r.CheckUid)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Фильтрует список чеков: отсекает дубликаты, уже лежащие в БД (из CSV/XLSX/XML),
    /// и повторы внутри одного загружаемого файла.
    /// </summary>
    public static DeduplicationSummary FilterDuplicates(IEnumerable<Receipt> incomingReceipts)
    {
        var summary = new DeduplicationSummary();
        var knownKeys = LoadExistingDatabaseKeys();
        var batchKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var receipt in incomingReceipts)
        {
            var key = ReceiptMapper.ComputeCheckUid(receipt);

            if (batchKeys.Contains(key))
            {
                summary.Duplicates.Add((receipt, $"Дубликат внутри файла (ФД №{receipt.FiscalDocumentNumber}, ФП {receipt.FiscalSign})"));
                continue;
            }

            if (knownKeys.Contains(key))
            {
                summary.Duplicates.Add((receipt, $"Чек уже загружен в БД ранее (ФД №{receipt.FiscalDocumentNumber}, ФП {receipt.FiscalSign})"));
                continue;
            }

            batchKeys.Add(key);
            knownKeys.Add(key);
            summary.UniqueReceipts.Add(receipt);
        }

        return summary;
    }

    /// <summary>
    /// Удаляет из БД все дубликаты чеков (оставляя только первую загруженную запись по ключу ФН+ФД+ФП / ФП+Дата+Сумма).
    /// Возвращает количество удалённых дублей.
    /// </summary>
    public static int RemoveDuplicateReceiptsFromDatabase()
    {
        using var db = new CheckControlDbContext(CommonDatabase.CreateOptions<CheckControlDbContext>());

        var all = db.Receipts.AsNoTracking()
     .OrderBy(r => r.Id)
     .Select(r => new
     {
         r.Id,
         r.FiscalDriveNumber,
         r.RegistrationNumber,
         r.FiscalDocumentNumber,
         r.FiscalSign,
         r.SettlementDate,
         r.TotalSum
     })
     .ToList();

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var duplicateIds = new List<long>();

        foreach (var item in all)
        {
            string fullKey = BuildCanonicalKey(item.FiscalDriveNumber, item.RegistrationNumber, item.FiscalDocumentNumber, item.FiscalSign, item.SettlementDate, item.TotalSum);
            string shortKey = BuildCanonicalKey(null, null, item.FiscalDocumentNumber, item.FiscalSign, item.SettlementDate, item.TotalSum);


            if (seen.Contains(fullKey) || seen.Contains(shortKey))
            {
                duplicateIds.Add(item.Id);
            }
            else
            {
                seen.Add(fullKey);
                seen.Add(shortKey);
            }
        }

        if (duplicateIds.Count > 0)
        {
            db.SourceRequisites.Where(s => duplicateIds.Contains(s.ReceiptId)).ExecuteDelete();
            db.Receipts.Where(r => duplicateIds.Contains(r.Id)).ExecuteDelete();
        }

        return duplicateIds.Count;
    }


}
