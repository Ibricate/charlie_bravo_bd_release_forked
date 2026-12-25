using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using charlie_bravo_bd.DataBase;
using CheckControl.Core.Data;
using CheckControl.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace charlie_bravo_bd.Analytics;

public class MonthlyTurnoverRow
{
    public int Year { get; set; }
    public int Month { get; set; }
    public string MonthLabel => $"{Month:D2}.{Year}";
    public decimal IncomeRub { get; set; }
    public decimal ReturnRub { get; set; }
    public decimal NetRevenueRub { get; set; }
    public int ReceiptsCount { get; set; }
    public double BarHeight { get; set; }
}

public class SnoTurnoverRow
{
    public int TaxSystemCode { get; set; }
    public string TaxSystemName { get; set; } = "";
    public decimal IncomeRub { get; set; }
    public decimal ReturnRub { get; set; }
    public decimal NetRevenueRub { get; set; }
    public int ReceiptsCount { get; set; }
}

public class ControlLimitItem
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? TaxSystemCode { get; set; }
    public string TaxSystemName { get; set; } = "Все СНО";
    public string PeriodType { get; set; } = "Year";
    public decimal LimitRub { get; set; }
    public int WarningPercent { get; set; }
}

public class ControlLimitStatus : ControlLimitItem
{
    public decimal CurrentTurnoverRub { get; set; }
    public decimal RemainingRub => LimitRub - CurrentTurnoverRub;
    public double UsedPercent => LimitRub > 0 ? Math.Round((double)(CurrentTurnoverRub / LimitRub * 100m), 2) : 0;
    public double ClampedPercent => Math.Min(100, Math.Max(0, UsedPercent));

    public string StatusText =>
        CurrentTurnoverRub > LimitRub ? "ПРЕВЫШЕН ЛИМИТ" :
        UsedPercent >= WarningPercent ? "Приближение к лимиту" : "В пределах нормы";
}

public class AnalyticsDashboardData
{
    public decimal PeriodNetTurnoverRub { get; set; }
    public decimal PeriodIncomeRub { get; set; }
    public decimal PeriodReturnRub { get; set; }
    public decimal YearNetTurnoverRub { get; set; }
    public int SelectedYear { get; set; }

    public decimal CashRub { get; set; }
    public decimal CashlessRub { get; set; }
    public decimal OtherPaymentsRub { get; set; }
    public double CashPercent { get; set; }
    public double CashlessPercent { get; set; }

    public List<MonthlyTurnoverRow> ByMonths { get; set; } = new();
    public List<SnoTurnoverRow> BySno { get; set; } = new();
    public List<ControlLimitStatus> Limits { get; set; } = new();
}

public class AnalyticsService
{
    private readonly string _limitsFilePath;

    public AnalyticsService(string _ = "")
    {
        var folder = Path.GetDirectoryName(CommonDatabase.DatabasePath)
                     ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CharlieBravoBd");
        Directory.CreateDirectory(folder);
        _limitsFilePath = Path.Combine(folder, "user_control_limits.json");
    }

    public async Task<AnalyticsDashboardData> LoadDashboardAsync(DateTime dateFrom, DateTime dateTo)
    {
        return await Task.Run(() => BuildDashboard(dateFrom.Date, dateTo.Date.AddDays(1).AddTicks(-1)));
    }

    private AnalyticsDashboardData BuildDashboard(DateTime from, DateTime to)
    {
        var result = new AnalyticsDashboardData { SelectedYear = to.Year };
        var yearStart = new DateTime(to.Year, 1, 1);
        var yearEnd = new DateTime(to.Year, 12, 31, 23, 59, 59);

        List<Receipt> allReceipts;
        using (var db = new CheckControlDbContext(CommonDatabase.CreateOptions<CheckControlDbContext>()))
        {
            allReceipts = db.Receipts.AsNoTracking().ToList();
        }

        // Расчёт чистой суммы чека с учётом признака расчёта (приход / возврат)
        static decimal SignedTotal(Receipt r) => IsReturn(r) ? -r.TotalSum : r.TotalSum;
        static decimal SignedCash(Receipt r) => IsReturn(r) ? -r.CashSum : r.CashSum;
        static decimal SignedElectronic(Receipt r) => IsReturn(r) ? -r.ElectronicSum : r.ElectronicSum;

        var periodReceipts = allReceipts
            .Where(r => r.SettlementDate >= from && r.SettlementDate <= to)
            .ToList();

        // 1. Обороты за выбранный период и календарный год
        result.PeriodIncomeRub = periodReceipts.Where(r => !IsReturn(r)).Sum(r => r.TotalSum);
        result.PeriodReturnRub = periodReceipts.Where(IsReturn).Sum(r => r.TotalSum);
        result.PeriodNetTurnoverRub = result.PeriodIncomeRub - result.PeriodReturnRub;

        var yearReceipts = allReceipts
            .Where(r => r.SettlementDate >= yearStart && r.SettlementDate <= yearEnd)
            .ToList();
        result.YearNetTurnoverRub = yearReceipts.Sum(SignedTotal);

        // 2. Агрегация по месяцам (для таблицы и диаграммы)
        result.ByMonths = periodReceipts
            .GroupBy(r => new { r.SettlementDate.Year, r.SettlementDate.Month })
            .OrderBy(g => g.Key.Year).ThenBy(g => g.Key.Month)
            .Select(g =>
            {
                var inc = g.Where(r => !IsReturn(r)).Sum(r => r.TotalSum);
                var ret = g.Where(IsReturn).Sum(r => r.TotalSum);
                return new MonthlyTurnoverRow
                {
                    Year = g.Key.Year,
                    Month = g.Key.Month,
                    IncomeRub = inc,
                    ReturnRub = ret,
                    NetRevenueRub = inc - ret,
                    ReceiptsCount = g.Count()
                };
            })
            .ToList();

        decimal maxMonth = result.ByMonths.Count > 0 ? result.ByMonths.Max(x => x.NetRevenueRub) : 0m;
        foreach (var m in result.ByMonths)
        {
            m.BarHeight = maxMonth > 0 ? Math.Max(6, (double)(m.NetRevenueRub / maxMonth * 150m)) : 6;
        }

        // 3. Агрегация по СНО
        result.BySno = periodReceipts
            .GroupBy(r => NormalizeSnoName(r.TaxationSystem))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var inc = g.Where(r => !IsReturn(r)).Sum(r => r.TotalSum);
                var ret = g.Where(IsReturn).Sum(r => r.TotalSum);
                return new SnoTurnoverRow
                {
                    TaxSystemCode = MapSnoToCode(g.Key),
                    TaxSystemName = g.Key,
                    IncomeRub = inc,
                    ReturnRub = ret,
                    NetRevenueRub = inc - ret,
                    ReceiptsCount = g.Count()
                };
            })
            .ToList();

        // 4. Наличные и безналичные платежи + проценты
        result.CashRub = periodReceipts.Sum(SignedCash);
        result.CashlessRub = periodReceipts.Sum(SignedElectronic);
        result.OtherPaymentsRub = Math.Max(0m, result.PeriodNetTurnoverRub - result.CashRub - result.CashlessRub);

        decimal totalPay = result.CashRub + result.CashlessRub + result.OtherPaymentsRub;
        if (totalPay > 0)
        {
            result.CashPercent = Math.Round((double)(result.CashRub / totalPay * 100m), 1);
            result.CashlessPercent = Math.Round((double)(result.CashlessRub / totalPay * 100m), 1);
        }

        // 5. Контроль пользовательских лимитов
        var savedLimits = LoadLimits();
        foreach (var lim in savedLimits)
        {
            var source = lim.PeriodType == "Year" ? yearReceipts : periodReceipts;
            var filtered = lim.TaxSystemCode.HasValue
                ? source.Where(r => MapSnoToCode(NormalizeSnoName(r.TaxationSystem)) == lim.TaxSystemCode.Value)
                : source;

            result.Limits.Add(new ControlLimitStatus
            {
                Id = lim.Id,
                Name = lim.Name,
                TaxSystemCode = lim.TaxSystemCode,
                TaxSystemName = lim.TaxSystemName,
                PeriodType = lim.PeriodType,
                LimitRub = lim.LimitRub,
                WarningPercent = lim.WarningPercent,
                CurrentTurnoverRub = filtered.Sum(SignedTotal)
            });
        }

        return result;
    }

    public Task SaveLimitAsync(string name, int? taxSystemCode, string periodType, decimal limitRub, int warningPercent)
    {
        var limits = LoadLimits();
        int nextId = limits.Count > 0 ? limits.Max(x => x.Id) + 1 : 1;

        limits.Add(new ControlLimitItem
        {
            Id = nextId,
            Name = string.IsNullOrWhiteSpace(name) ? "Контрольный лимит" : name,
            TaxSystemCode = taxSystemCode,
            TaxSystemName = CodeToSnoName(taxSystemCode),
            PeriodType = periodType,
            LimitRub = limitRub,
            WarningPercent = warningPercent
        });

        File.WriteAllText(_limitsFilePath, JsonSerializer.Serialize(limits, new JsonSerializerOptions { WriteIndented = true }));
        return Task.CompletedTask;
    }

    private List<ControlLimitItem> LoadLimits()
    {
        if (!File.Exists(_limitsFilePath))
        {
            var defaults = new List<ControlLimitItem>
            {
                new()
                {
                    Id = 1,
                    Name = "Годовой лимит выручки (ПСН)",
                    TaxSystemCode = 32,
                    TaxSystemName = "ПСН",
                    PeriodType = "Year",
                    LimitRub = 60_000_000m,
                    WarningPercent = 80
                }
            };
            File.WriteAllText(_limitsFilePath, JsonSerializer.Serialize(defaults, new JsonSerializerOptions { WriteIndented = true }));
            return defaults;
        }

        try
        {
            return JsonSerializer.Deserialize<List<ControlLimitItem>>(File.ReadAllText(_limitsFilePath)) ?? new();
        }
        catch
        {
            return new();
        }
    }

    private static bool IsReturn(Receipt r)
    {
        var op = (r.OperationText ?? string.Empty).ToLowerInvariant();
        return op.Contains("возврат");
    }

    private static string NormalizeSnoName(string? raw)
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

    private static int MapSnoToCode(string normalized) => normalized switch
    {
        "ОСН" => 1,
        "УСН доход" => 2,
        "УСН доход-расход" => 4,
        "ЕСХН" => 16,
        "ПСН" => 32,
        _ => 0
    };

    private static string CodeToSnoName(int? code) => code switch
    {
        1 => "ОСН",
        2 => "УСН доход",
        4 => "УСН доход-расход",
        16 => "ЕСХН",
        32 => "ПСН",
        _ => "Все СНО"
    };
}