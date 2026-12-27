using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using charlie_bravo_bd.DataBase;
using CheckControl.Core.Data;
using CheckControl.Core.Import;
using CheckControl.Core.Models;
using Microsoft.EntityFrameworkCore;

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
    public string CheckUid { get; set; } = "";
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
    /// <summary>Итоговая ссылка на чек (из источника либо URL проверки ФНС).</summary>
    public string ReceiptUrl { get; set; } = "";
    public string ReceiptLink => ReceiptUrl;
    public string ReceiptLinkText => string.IsNullOrEmpty(ReceiptLink) ? "—" : "Открыть чек";
    public bool HasReceiptLink => !string.IsNullOrEmpty(ReceiptLink);
    /// <summary>Признак дубля по каноническому фискальному ключу.</summary>
    public bool IsDuplicate { get; set; }
    public string DuplicateText => IsDuplicate ? "Дубль" : "—";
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
        : this(Path.Combine(
            Path.GetDirectoryName(CommonDatabase.DatabasePath)
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CharlieBravoBd"),
            "ip_profiles.json"))
    {
    }

    public IpFilterService(string profilesPath)
    {
        var folder = Path.GetDirectoryName(profilesPath)
                     ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CharlieBravoBd");
        Directory.CreateDirectory(folder);
        _profilesPath = profilesPath;
    }

    public List<IpProfileConfig> LoadProfiles()
    {
        if (!File.Exists(_profilesPath))
        {
            return new List<IpProfileConfig>();
        }

        try
        {
            var profiles = JsonSerializer.Deserialize<List<IpProfileConfig>>(File.ReadAllText(_profilesPath))
                           ?? new List<IpProfileConfig>();

            var cleaned = profiles.Where(p => !(NormalizeInn(p.Inn) == "390600000000"
                                                && p.IpName == "ИП по умолчанию")).ToList();
            if (cleaned.Count != profiles.Count)
            {
                SaveProfiles(cleaned);
            }

            return cleaned;
        }
        catch
        {
            return new();
        }
    }

    public IpProfileConfig? FindProfileByInn(string? inn)
    {
        var key = NormalizeInn(inn);
        if (key.Length == 0)
        {
            return null;
        }

        return LoadProfiles().FirstOrDefault(p => NormalizeInn(p.Inn) == key);
    }

    public void SaveProfiles(List<IpProfileConfig> profiles)
    {
        File.WriteAllText(_profilesPath, JsonSerializer.Serialize(profiles, new JsonSerializerOptions { WriteIndented = true }));
    }

    public void UpsertProfile(IpProfileConfig profile)
    {
        var list = LoadProfiles();
        var key = NormalizeInn(profile.Inn);
        var existing = list.FirstOrDefault(p => key.Length > 0 && NormalizeInn(p.Inn) == key);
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
                .ThenBy(r => r.Id)
                .ToList();
        }

        var profilesByInn = LoadProfiles()
            .Where(p => NormalizeInn(p.Inn).Length > 0)
            .GroupBy(p => NormalizeInn(p.Inn))
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);

        var duplicateKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var group in receipts.GroupBy(CanonicalFiscalKey))
        {
            if (group.Count() > 1)
            {
                var first = group.OrderBy(r => r.Id).First();
                foreach (var other in group.Where(r => r.Id != first.Id))
                {
                    duplicateKeys.Add(other.CheckUid);
                }
            }
        }

        var evaluated = new List<FilteredReceiptRow>();

        foreach (var r in receipts)
        {
            string ipName = !string.IsNullOrWhiteSpace(r.ShopName)
                ? r.ShopName!
                : (!string.IsNullOrWhiteSpace(r.TaxpayerName) ? r.TaxpayerName! : "Не указан ИП");

            string receiptInn = NormalizeInn(r.TaxpayerInn);
            var profile = ResolveProfile(receiptInn, activeProfile, profilesByInn);

            string ipInn = receiptInn.Length > 0
                ? receiptInn
                : (profile?.Inn ?? activeProfile.Inn);

            string cashbox = !string.IsNullOrWhiteSpace(r.CashRegisterName)
                ? r.CashRegisterName!
                : "Касса не указана";

            string normSno = NormalizeSno(r.TaxationSystem);
            var issues = new List<string>();
            bool isDuplicate = duplicateKeys.Contains(r.CheckUid);

            if (isDuplicate)
            {
                issues.Add($"Дубликат чека: совпадают фискальные реквизиты (ФД {r.FiscalDocumentNumber}, ФП {r.FiscalSign})");
            }

            // 1. Проверка плательщика НДС по профилю ИП (на базе ИНН)
            bool hasNonZeroVatInRequisites = r.Requisites.Any(req =>
                IsVatAmountField(req.FieldName) &&
                ReceiptMapper.TryParseMoney(req.FieldValue, out var v) &&
                v > 0m);

            if (profile is not null && !profile.IsVatPayer && (r.VatSum > 0m || hasNonZeroVatInRequisites))
            {
                issues.Add($"ИП (ИНН {ipInn}) не является плательщиком НДС, но в чеке заполнен НДС ({r.VatSum:N2} ₽)");
            }

            // 1б. Проверка разрешённых ставок НДС для плательщика НДС
            if (profile is not null && profile.IsVatPayer && profile.AllowedVatRates.Count > 0)
            {
                var disallowedRates = FindDisallowedVatRates(r.Requisites, profile.AllowedVatRates);
                if (disallowedRates.Count > 0)
                {
                    issues.Add($"В чеке указаны неразрешённые ставки НДС: {string.Join(", ", disallowedRates)}");
                }
            }

            // 2. Проверка СНО по выбранным галочкам
            if (checkedSnos.Count > 0 && !checkedSnos.Contains(normSno))
            {
                issues.Add($"СНО чека «{r.TaxationSystem ?? "не указана"}» не отмечена в разрешённых фильтрах");
            }

            // 3. Проверка сходимости суммы оплат с итоговой суммой чека
            decimal paidTotal = r.CashSum + r.ElectronicSum;
            if (paidTotal > 0m && Math.Abs(paidTotal - r.TotalSum) > 0.01m)
            {
                issues.Add($"Сумма оплат ({paidTotal:N2} ₽) не совпадает с итогом чека ({r.TotalSum:N2} ₽)");
            }

            // 4. Проверка статуса чека в ФНС (из исходных реквизитов, если есть колонка «Статус чека в ФНС»)
            var fnsStatus = r.Requisites.FirstOrDefault(req =>
                req.FieldName.Contains("Статус чека", StringComparison.OrdinalIgnoreCase))?.FieldValue?.Trim();
            if (!string.IsNullOrEmpty(fnsStatus) &&
                !fnsStatus.Equals("Принят", StringComparison.OrdinalIgnoreCase) &&
                !fnsStatus.Equals("ОК", StringComparison.OrdinalIgnoreCase))
            {
                issues.Add($"Чек не принят ФНС (статус: {fnsStatus})");
            }

            // 3б. Обязательная проверка фискальных реквизитов (ФПД, ФН, РНМ) по 54-ФЗ
            if (string.IsNullOrWhiteSpace(r.FiscalSign) || r.FiscalSign.Length != 10 || !r.FiscalSign.All(char.IsDigit))
            {
                issues.Add("Не указан или некорректен ФПД (должен быть 10 цифр)");
            }

            if (string.IsNullOrWhiteSpace(r.FiscalDriveNumber) || r.FiscalDriveNumber.Length is < 10 or > 16 || !r.FiscalDriveNumber.All(char.IsDigit))
            {
                issues.Add("Не указан или некорректен номер ФН (должен быть 10–16 цифр)");
            }

            if (string.IsNullOrWhiteSpace(r.RegistrationNumber) || r.RegistrationNumber.Length is < 14 or > 16 || !r.RegistrationNumber.All(char.IsDigit))
            {
                issues.Add("Не указан или некорректен РНМ ККТ (должен быть 14–16 цифр)");
            }


            evaluated.Add(new FilteredReceiptRow
            {
                ReceiptId = r.Id,
                CheckUid = r.CheckUid,
                FiscalDocumentNumber = r.FiscalDocumentNumber,
                FiscalSign = r.FiscalSign,
                SettlementDate = r.SettlementDate,
                IpName = ipName,
                IpInn = ipInn,
                CashRegisterName = cashbox,
                TaxationSystem = normSno,
                TotalSum = r.TotalSum,
                VatSum = r.VatSum,
                ReceiptUrl = CheckControl.Core.Models.ReceiptLink.Resolve(
                    r.ReceiptUrl, r.FiscalDriveNumber, r.FiscalDocumentNumber, r.FiscalSign,
                    r.TotalSum, r.SettlementDate, r.OperationType),
                IsDuplicate = isDuplicate,
                HasViolation = issues.Count > 0,
                ViolationMessage = string.Join("; ", issues)
            });
        }

        var result = new FilterEvaluationResult();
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

    public static string NormalizeInn(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return string.Empty;
        return new string(raw.Where(char.IsDigit).ToArray());
    }

    private static IpProfileConfig? ResolveProfile(
        string receiptInn,
        IpProfileConfig activeProfile,
        Dictionary<string, IpProfileConfig> profilesByInn)
    {
        if (receiptInn.Length > 0 && profilesByInn.TryGetValue(receiptInn, out var saved))
        {
            return saved;
        }

        var activeInn = NormalizeInn(activeProfile.Inn);
        if (receiptInn.Length == 0 || activeInn.Length == 0 || receiptInn == activeInn)
        {
            return activeProfile;
        }

        return null;
    }

    private static string CanonicalFiscalKey(Receipt r)
    {
        var fn = new string((r.FiscalDriveNumber ?? string.Empty).Where(char.IsDigit).ToArray()).TrimStart('0');
        var fp = new string((r.FiscalSign ?? string.Empty).Where(char.IsDigit).ToArray()).TrimStart('0');

        if (fn.Length > 0 && r.FiscalDocumentNumber > 0 && fp.Length > 0)
        {
            return $"FN:{fn}|FD:{r.FiscalDocumentNumber}|FP:{fp}";
        }

        return "UID:" + r.CheckUid;
    }

    private static bool IsVatAmountField(string? fieldName)
    {
        if (string.IsNullOrWhiteSpace(fieldName)) return false;
        var n = fieldName.Trim().ToLowerInvariant().Replace('ё', 'е');
        if (n.Contains("без ндс") || n.Contains("ндс 0%") || n.Contains("0%")) return false;
        return n.Contains("ндс") || n == "vatsum" || n == "vat";
    }

    private static List<string> FindDisallowedVatRates(
        IEnumerable<SourceRequisite> requisites,
        List<string> allowedRates)
    {
        var allowed = new HashSet<string>(allowedRates, StringComparer.Ordinal);
        var found = new List<string>();

        foreach (var req in requisites)
        {
            if (!IsVatAmountField(req.FieldName)
                || !ReceiptMapper.TryParseMoney(req.FieldValue, out var amount)
                || amount <= 0m)
            {
                continue;
            }

            var rate = ExtractVatRateToken(req.FieldName);
            if (rate.Length > 0 && !allowed.Contains(rate) && !found.Contains(rate))
            {
                found.Add(rate);
            }
        }

        return found;
    }

    private static string ExtractVatRateToken(string fieldName)
    {
        var normalized = fieldName.Trim().ToUpperInvariant().Replace('ё', 'е');

        var slashIndex = normalized.IndexOf('/');
        if (slashIndex > 0)
        {
            var start = normalized.LastIndexOf(' ', slashIndex);
            var token = normalized[(start + 1)..].Trim();
            if (token.Length > 0 && token.All(c => char.IsDigit(c) || c == '/'))
            {
                return token;
            }
        }

        var percentIndex = normalized.IndexOf('%');
        if (percentIndex > 0)
        {
            var start = normalized.LastIndexOf(' ', percentIndex);
            var token = normalized[(start + 1)..percentIndex].Trim();
            if (token.Length > 0 && token.All(char.IsDigit))
            {
                return token;
            }
        }

        return string.Empty;
    }
}