using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Threading.Tasks;
using charlie_bravo_bd.DataBase;
using CheckControl.Core.Data;
using CheckControl.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace charlie_bravo_bd.Analytics;

public enum ChartGroupingMode
{
    ByMonths = 0,
    ByQuarters = 1,
    ByYears = 2
}

public class ChartPeriodRow
{
    public string PeriodLabel { get; set; } = "";
    public decimal IncomeRub { get; set; }
    public decimal ReturnRub { get; set; }
    public decimal NetRevenueRub { get; set; }
    public double SharePercent { get; set; } // Значение столбца в % от общего итога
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
    public double SharePercent { get; set; }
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

    public List<string> AvailableShops { get; set; } = new();
    public List<string> AvailableCashboxes { get; set; } = new();

    public List<ChartPeriodRow> ChartRows { get; set; } = new();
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

    public async Task<AnalyticsDashboardData> LoadDashboardAsync(
        int selectedYear,
        ChartGroupingMode groupingMode,
        string? shopFilter = null,
        string? cashboxFilter = null)
    {
        return await Task.Run(() => BuildDashboard(selectedYear, groupingMode, shopFilter, cashboxFilter));
    }

    private AnalyticsDashboardData BuildDashboard(
        int selectedYear,
        ChartGroupingMode groupingMode,
        string? shopFilter,
        string? cashboxFilter)
    {
        var result = new AnalyticsDashboardData { SelectedYear = selectedYear };

        List<Receipt> allReceipts;
        using (var db = new CheckControlDbContext(CommonDatabase.CreateOptions<CheckControlDbContext>()))
        {
            allReceipts = db.Receipts.AsNoTracking().ToList();
        }

        // Списки доступных магазинов и касс для фильтров
        result.AvailableShops = allReceipts
            .Select(r => string.IsNullOrWhiteSpace(r.ShopName) ? "Без названия магазина" : r.ShopName!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x)
            .ToList();

        var receiptsByShop = string.IsNullOrWhiteSpace(shopFilter) || shopFilter == "Все магазины"
            ? allReceipts
            : allReceipts.Where(r => (string.IsNullOrWhiteSpace(r.ShopName) ? "Без названия магазина" : r.ShopName!.Trim())
                .Equals(shopFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        result.AvailableCashboxes = receiptsByShop
            .Select(r => string.IsNullOrWhiteSpace(r.CashRegisterName) ? "Без названия кассы" : r.CashRegisterName!.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(x => x)
            .ToList();

        var filteredReceipts = string.IsNullOrWhiteSpace(cashboxFilter) || cashboxFilter == "Все кассы"
            ? receiptsByShop
            : receiptsByShop.Where(r => (string.IsNullOrWhiteSpace(r.CashRegisterName) ? "Без названия кассы" : r.CashRegisterName!.Trim())
                .Equals(cashboxFilter, StringComparison.OrdinalIgnoreCase)).ToList();

        static bool IsReturn(Receipt r) => (r.OperationText ?? string.Empty).Contains("возврат", StringComparison.OrdinalIgnoreCase);
        static decimal SignedTotal(Receipt r) => IsReturn(r) ? -r.TotalSum : r.TotalSum;
        static decimal SignedCash(Receipt r) => IsReturn(r) ? -r.CashSum : r.CashSum;
        static decimal SignedElectronic(Receipt r) => IsReturn(r) ? -r.ElectronicSum : r.ElectronicSum;

        // Чеки за выбранный год (для годового итога, кварталов и месяцев)
        var yearReceipts = filteredReceipts
            .Where(r => r.SettlementDate.Year == selectedYear)
            .ToList();

        result.YearNetTurnoverRub = yearReceipts.Sum(SignedTotal);

        // Рабочий набор: если выбран режим "По годам" — берём все годы, иначе выбранный год
        var targetReceipts = groupingMode == ChartGroupingMode.ByYears ? filteredReceipts : yearReceipts;

        result.PeriodIncomeRub = targetReceipts.Where(r => !IsReturn(r)).Sum(r => r.TotalSum);
        result.PeriodReturnRub = targetReceipts.Where(IsReturn).Sum(r => r.TotalSum);
        result.PeriodNetTurnoverRub = result.PeriodIncomeRub - result.PeriodReturnRub;

        // Группировка столбцов диаграммы: по годам / по кварталам / по месяцам
        if (groupingMode == ChartGroupingMode.ByYears)
        {
            result.ChartRows = filteredReceipts
                .GroupBy(r => r.SettlementDate.Year)
                .OrderBy(g => g.Key)
                .Select(g => CreatePeriodRow($"{g.Key} г.", g.ToList()))
                .ToList();
        }
        else if (groupingMode == ChartGroupingMode.ByQuarters)
        {
            result.ChartRows = yearReceipts
                .GroupBy(r => (r.SettlementDate.Month - 1) / 3 + 1)
                .OrderBy(g => g.Key)
                .Select(g => CreatePeriodRow($"{g.Key} кв. {selectedYear}", g.ToList()))
                .ToList();
        }
        else
        {
            result.ChartRows = yearReceipts
                .GroupBy(r => r.SettlementDate.Month)
                .OrderBy(g => g.Key)
                .Select(g => CreatePeriodRow($"{g.Key:D2}.{selectedYear}", g.ToList()))
                .ToList();
        }

        // Расчёт % каждого столбца от общей суммы и высоты столбца
        decimal totalPositive = result.ChartRows.Where(x => x.NetRevenueRub > 0).Sum(x => x.NetRevenueRub);
        decimal maxVal = result.ChartRows.Count > 0 ? result.ChartRows.Max(x => x.NetRevenueRub) : 0m;

        foreach (var row in result.ChartRows)
        {
            row.SharePercent = totalPositive > 0 && row.NetRevenueRub > 0
                ? Math.Round((double)(row.NetRevenueRub / totalPositive * 100m), 1)
                : 0.0;
            row.BarHeight = maxVal > 0 && row.NetRevenueRub > 0
                ? Math.Max(8, (double)(row.NetRevenueRub / maxVal * 150m))
                : 8;
        }

        // Разбивка по СНО
        result.BySno = targetReceipts
            .GroupBy(r => NormalizeSnoName(r.TaxationSystem))
            .OrderBy(g => g.Key)
            .Select(g =>
            {
                var inc = g.Where(r => !IsReturn(r)).Sum(r => r.TotalSum);
                var ret = g.Where(IsReturn).Sum(r => r.TotalSum);
                var net = inc - ret;
                return new SnoTurnoverRow
                {
                    TaxSystemCode = MapSnoToCode(g.Key),
                    TaxSystemName = g.Key,
                    IncomeRub = inc,
                    ReturnRub = ret,
                    NetRevenueRub = net,
                    SharePercent = result.PeriodNetTurnoverRub > 0
                        ? Math.Round((double)(net / result.PeriodNetTurnoverRub * 100m), 1)
                        : 0.0,
                    ReceiptsCount = g.Count()
                };
            })
            .ToList();

        // Наличные и безналичные
        result.CashRub = targetReceipts.Sum(SignedCash);
        result.CashlessRub = targetReceipts.Sum(SignedElectronic);
        result.OtherPaymentsRub = Math.Max(0m, result.PeriodNetTurnoverRub - result.CashRub - result.CashlessRub);

        decimal totalPay = result.CashRub + result.CashlessRub + result.OtherPaymentsRub;
        if (totalPay > 0)
        {
            result.CashPercent = Math.Round((double)(result.CashRub / totalPay * 100m), 1);
            result.CashlessPercent = Math.Round((double)(result.CashlessRub / totalPay * 100m), 1);
        }

        // Контроль пользовательских лимитов
        var savedLimits = LoadLimits();
        foreach (var lim in savedLimits)
        {
            var source = lim.PeriodType == "Year" ? yearReceipts : targetReceipts;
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

        static ChartPeriodRow CreatePeriodRow(string label, List<Receipt> items)
        {
            var inc = items.Where(r => !IsReturn(r)).Sum(r => r.TotalSum);
            var ret = items.Where(IsReturn).Sum(r => r.TotalSum);
            return new ChartPeriodRow
            {
                PeriodLabel = label,
                IncomeRub = inc,
                ReturnRub = ret,
                NetRevenueRub = inc - ret,
                ReceiptsCount = items.Count
            };
        }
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