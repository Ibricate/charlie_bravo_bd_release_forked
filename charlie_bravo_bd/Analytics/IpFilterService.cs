using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using charlie_bravo_bd.DataBase;
using CheckControl.Core.Data;
using CheckControl.Core.Models;
using Microsoft.EntityFrameworkCore;
using CheckControl.Core.Import;

namespace charlie_bravo_bd.Analytics;

public class IpProfileConfig
{
    public string Inn { get; set; } = "";
    public string IpName { get; set; } = "";
    public bool IsVatPayer { get; set; } = false;
    public List<string> AllowedSnos { get; set; } = new() { "ПСН" };
    public List<string> AllowedVatRates { get; set; } = new();
}

public class FilteredReceiptRow
{
    public long ReceiptId { get; set; }
    public long FiscalDocumentNumber { get; set; }
    public string FiscalSign { get; set; } = "";
    public DateTime SettlementDate { get; set; }
    public string SettlementDateText => SettlementDate.ToString("dd.MM.yyyy HH:mm:ss");
    public string IpName { get; set; } = "";
    public string IpInn { get; set; } = "";
    public string CashRegisterName { get; set; } = "";
    public string TaxationSystem { get; set; } = "";
    public decimal TotalSum { get; set; }
    public decimal VatSum { get; set; }
    public bool HasViolation { get; set; }
    public string ViolationStatus => HasViolation ? "Ошибка / Нарушение" : "ОК";
    public string ViolationMessage { get; set; } = "";
}

public class IpGroupSummary
{
    public string IpKey { get; set; } = "";
    public string IpName { get; set; } = "";
    public string IpInn { get; set; } = "";
    public int TotalReceipts { get; set; }
    public int ErrorReceipts { get; set; }
    public decimal TotalSum { get; set; }
}

public class CashboxGroupSummary
{
    public string CashRegisterName { get; set; } = "";
    public string IpName { get; set; } = "";
    public int TotalReceipts { get; set; }
    public int ErrorReceipts { get; set; }
    public decimal TotalSum { get; set; }
}

public class FilterEvaluationResult
{
    public List<FilteredReceiptRow> AllRows { get; set; } = new();
    public List<FilteredReceiptRow> ErrorRows => AllRows.Where(r => r.HasViolation).ToList();
    public List<IpGroupSummary> IpGroups { get; set; } = new();
    public List<CashboxGroupSummary> CashboxGroups { get; set; } = new();
}

public class IpFilterService
{
    private readonly string _profilesPath;

    public IpFilterService()
    {
        var folder = Path.GetDirectoryName(CommonDatabase.DatabasePath)
                     ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CharlieBravoBd");
        Directory.CreateDirectory(folder);
        _profilesPath = Path.Combine(folder, "ip_profiles.json");
    }

    public List<IpProfileConfig> LoadProfiles()
    {
        if (!File.Exists(_profilesPath))
        {
            var defaults = new List<IpProfileConfig>
            {
                new()
                {
                    Inn = "390600000000",
                    IpName = "ИП по умолчанию",
                    IsVatPayer = false,
                    AllowedSnos = new List<string> { "ПСН", "УСН доход", "УСН доход-расход", "ОСН", "ЕСХН" }
                }
            };
            SaveProfiles(defaults);
            return defaults;
        }

        try
        {
            return JsonSerializer.Deserialize<List<IpProfileConfig>>(File.ReadAllText(_profilesPath)) ?? new();
        }
        catch
        {
            return new();
        }
    }

    public void SaveProfiles(List<IpProfileConfig> profiles)
    {
        File.WriteAllText(_profilesPath, JsonSerializer.Serialize(profiles, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void UpsertProfile(IpProfileConfig profile)
    {
        var list = LoadProfiles();
        var existing = list.FirstOrDefault(p => p.Inn == profile.Inn && !string.IsNullOrWhiteSpace(profile.Inn));
        if (existing != null)
        {
            existing.IpName = profile.IpName;
            existing.IsVatPayer = profile.IsVatPayer;
            existing.AllowedSnos = profile.AllowedSnos;
            existing.AllowedVatRates = profile.AllowedVatRates;
        }
        else
        {
            list.Add(profile);
        }
        SaveProfiles(list);
    }

    public FilterEvaluationResult Evaluate(
        IpProfileConfig activeProfile,
        HashSet<string> checkedSnos,
        bool onlyErrors)
    {
        List<Receipt> receipts;
        using (var db = new CheckControlDbContext(CommonDatabase.CreateOptions<CheckControlDbContext>()))
        {
            receipts = db.Receipts.AsNoTracking()
                .Include(r => r.Requisites)
                .OrderByDescending(r => r.SettlementDate)
                .ToList();
        }

        var evaluated = new List<FilteredReceiptRow>();

        foreach (var r in receipts)
        {
            string ipName = !string.IsNullOrWhiteSpace(r.ShopName)
                ? r.ShopName!
                : (!string.IsNullOrWhiteSpace(r.TaxpayerName) ? r.TaxpayerName! : "Не указан ИП");

            string ipInn = !string.IsNullOrWhiteSpace(r.TaxpayerInn)
                ? r.TaxpayerInn
                : activeProfile.Inn;

            string cashbox = !string.IsNullOrWhiteSpace(r.CashRegisterName)
                ? r.CashRegisterName!
                : "Касса не указана";

            string normSno = NormalizeSno(r.TaxationSystem);
            var issues = new List<string>();

            // 1. Проверка плательщика НДС по профилю ИП (на базе ИНН)
            bool hasNonZeroVatInRequisites = r.Requisites.Any(req =>
                IsVatAmountField(req.FieldName) &&
                ReceiptMapper.TryParseMoney(req.FieldValue, out var v) &&
                v > 0m);

            if (!activeProfile.IsVatPayer && (r.VatSum > 0m || hasNonZeroVatInRequisites))
            {
                issues.Add($"ИП (ИНН {ipInn}) не является плательщиком НДС, но в чеке заполнен НДС ({r.VatSum:N2} ₽)");
            }

            // 2. Проверка СНО по выбранным галочкам
            if (checkedSnos.Count > 0 && !checkedSnos.Contains(normSno))
            {
                issues.Add($"СНО чека «{r.TaxationSystem ?? "не указана"}» не отмечена в разрешённых фильтрах");
            }


            evaluated.Add(new FilteredReceiptRow
            {
                ReceiptId = r.Id,
                FiscalDocumentNumber = r.FiscalDocumentNumber,
                FiscalSign = r.FiscalSign,
                SettlementDate = r.SettlementDate,
                IpName = ipName,
                IpInn = ipInn,
                CashRegisterName = cashbox,
                TaxationSystem = normSno,
                TotalSum = r.TotalSum,
                VatSum = r.VatSum,
                HasViolation = issues.Count > 0,
                ViolationMessage = string.Join("; ", issues)
            });
        }

        var result = new FilterEvaluationResult();

        // Группировка по ИП (для отдельной вкладки по ИП)
        result.IpGroups = evaluated
            .GroupBy(x => new { x.IpName, x.IpInn })
            .Select(g => new IpGroupSummary
            {
                IpKey = $"{g.Key.IpName} ({g.Key.IpInn})",
                IpName = g.Key.IpName,
                IpInn = g.Key.IpInn,
                TotalReceipts = g.Count(),
                ErrorReceipts = g.Count(x => x.HasViolation),
                TotalSum = g.Sum(x => x.TotalSum)
            })
            .OrderBy(g => g.IpName)
            .ToList();

        // Группировка по кассам (для отдельной вкладки по кассам)
        result.CashboxGroups = evaluated
            .GroupBy(x => new { x.CashRegisterName, x.IpName })
            .Select(g => new CashboxGroupSummary
            {
                CashRegisterName = g.Key.CashRegisterName,
                IpName = g.Key.IpName,
                TotalReceipts = g.Count(),
                ErrorReceipts = g.Count(x => x.HasViolation),
                TotalSum = g.Sum(x => x.TotalSum)
            })
            .OrderBy(g => g.CashRegisterName)
            .ToList();

        result.AllRows = onlyErrors ? evaluated.Where(x => x.HasViolation).ToList() : evaluated;
        return result;
    }

    public static string NormalizeSno(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "Не указана";
        var s = raw.Trim().ToUpperInvariant();
        if (s.Contains("ПАТЕНТ") || s.Contains("ПСН")) return "ПСН";
        if (s.Contains("ДОХОД") && s.Contains("РАСХОД")) return "УСН доход-расход";
        if (s.Contains("УСН")) return "УСН доход";
        if (s.Contains("ОСН")) return "ОСН";
        if (s.Contains("ЕСХН")) return "ЕСХН";
        return raw.Trim();
    }

    private static bool IsVatAmountField(string? fieldName)
    {
        if (string.IsNullOrWhiteSpace(fieldName)) return false;
        var n = fieldName.Trim().ToLowerInvariant().Replace('ё', 'е');
        if (n.Contains("без ндс") || n.Contains("ндс 0%") || n.Contains("0%")) return false;
        return n.Contains("ндс") || n == "vatsum" || n == "vat";
    }
}
