using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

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
    public double BarHeight { get; set; } // Высота столбца для диаграммы в WPF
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

public class ControlLimitStatus
{
    public int Id { get; set; }
    public string Name { get; set; } = "";
    public int? TaxSystemCode { get; set; }
    public string TaxSystemName { get; set; } = "Все СНО";
    public string PeriodType { get; set; } = "Year"; // Year | CustomPeriod
    public decimal LimitRub { get; set; }
    public int WarningPercent { get; set; }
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
    // П. 1: Общий оборот за период и календарный год
    public decimal PeriodNetTurnoverRub { get; set; }
    public decimal PeriodIncomeRub { get; set; }
    public decimal PeriodReturnRub { get; set; }
    public decimal YearNetTurnoverRub { get; set; }
    public int SelectedYear { get; set; }

    // П. 3: Наличные / безналичные и проценты
    public decimal CashRub { get; set; }
    public decimal CashlessRub { get; set; }
    public decimal OtherPaymentsRub { get; set; }
    public double CashPercent { get; set; }
    public double CashlessPercent { get; set; }

    // П. 2 и П. 6: Таблицы и диаграмма
    public List<MonthlyTurnoverRow> ByMonths { get; set; } = new();
    public List<SnoTurnoverRow> BySno { get; set; } = new();

    // П. 4 и П. 5: Контроль лимитов
    public List<ControlLimitStatus> Limits { get; set; } = new();
}

public class AnalyticsService
{
    private readonly string _connectionString;

    public AnalyticsService(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task<AnalyticsDashboardData> LoadDashboardAsync(DateTime dateFrom, DateTime dateTo)
    {
        var result = new AnalyticsDashboardData
        {
            SelectedYear = dateTo.Year
        };

        var fromOffset = new DateTimeOffset(dateFrom.Date, TimeSpan.FromHours(2));
        var toOffset = new DateTimeOffset(dateTo.Date.AddDays(1).AddTicks(-1), TimeSpan.FromHours(2));
        var yearStart = new DateTimeOffset(new DateTime(dateTo.Year, 1, 1), TimeSpan.FromHours(2));
        var yearEnd = new DateTimeOffset(new DateTime(dateTo.Year, 12, 31, 23, 59, 59), TimeSpan.FromHours(2));

        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();

        // 1. Оборот за выбранный период
        const string periodSql = @"
            SELECT
                COALESCE(SUM(CASE WHEN OperationType = 1 THEN TotalAmountKopecks ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN OperationType = 2 THEN TotalAmountKopecks ELSE 0 END), 0)
            FROM dbo.Receipts
            WHERE IssuedAt BETWEEN @from AND @to;";

        await using (var cmd = new SqlCommand(periodSql, conn))
        {
            cmd.Parameters.AddWithValue("@from", fromOffset);
            cmd.Parameters.AddWithValue("@to", toOffset);
            await using var r = await cmd.ExecuteReaderAsync();
            if (await r.ReadAsync())
            {
                result.PeriodIncomeRub = r.GetInt64(0) / 100m;
                result.PeriodReturnRub = r.GetInt64(1) / 100m;
                result.PeriodNetTurnoverRub = result.PeriodIncomeRub - result.PeriodReturnRub;
            }
        }

        // 2. Оборот за календарный год
        const string yearSql = @"
            SELECT COALESCE(SUM(
                CASE WHEN OperationType = 1 THEN TotalAmountKopecks
                     WHEN OperationType = 2 THEN -TotalAmountKopecks
                     ELSE 0 END), 0)
            FROM dbo.Receipts
            WHERE IssuedAt BETWEEN @yStart AND @yEnd;";

        await using (var cmd = new SqlCommand(yearSql, conn))
        {
            cmd.Parameters.AddWithValue("@yStart", yearStart);
            cmd.Parameters.AddWithValue("@yEnd", yearEnd);
            var val = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
            result.YearNetTurnoverRub = val / 100m;
        }

        // 3. Агрегация по месяцам (для таблицы и диаграммы динамики выручки)
        const string monthsSql = @"
            SELECT
                YEAR(IssuedAt) AS Y,
                MONTH(IssuedAt) AS M,
                COALESCE(SUM(CASE WHEN OperationType = 1 THEN TotalAmountKopecks ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN OperationType = 2 THEN TotalAmountKopecks ELSE 0 END), 0),
                COUNT(*)
            FROM dbo.Receipts
            WHERE IssuedAt BETWEEN @from AND @to
            GROUP BY YEAR(IssuedAt), MONTH(IssuedAt)
            ORDER BY Y, M;";

        await using (var cmd = new SqlCommand(monthsSql, conn))
        {
            cmd.Parameters.AddWithValue("@from", fromOffset);
            cmd.Parameters.AddWithValue("@to", toOffset);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var inc = r.GetInt64(2) / 100m;
                var ret = r.GetInt64(3) / 100m;
                result.ByMonths.Add(new MonthlyTurnoverRow
                {
                    Year = r.GetInt32(0),
                    Month = r.GetInt32(1),
                    IncomeRub = inc,
                    ReturnRub = ret,
                    NetRevenueRub = inc - ret,
                    ReceiptsCount = r.GetInt32(4)
                });
            }
        }

        // Масштабирование столбцов диаграммы (максимум 150 px)
        decimal maxMonth = result.ByMonths.Count > 0 ? result.ByMonths.Max(x => x.NetRevenueRub) : 0m;
        foreach (var m in result.ByMonths)
        {
            m.BarHeight = maxMonth > 0 ? Math.Max(6, (double)(m.NetRevenueRub / maxMonth * 150m)) : 6;
        }

        // 4. Агрегация по СНО
        const string snoSql = @"
            SELECT
                r.TaxSystemCode,
                ts.ShortName,
                COALESCE(SUM(CASE WHEN r.OperationType = 1 THEN r.TotalAmountKopecks ELSE 0 END), 0),
                COALESCE(SUM(CASE WHEN r.OperationType = 2 THEN r.TotalAmountKopecks ELSE 0 END), 0),
                COUNT(*)
            FROM dbo.Receipts r
            JOIN dbo.TaxSystems ts ON ts.Code = r.TaxSystemCode
            WHERE r.IssuedAt BETWEEN @from AND @to
            GROUP BY r.TaxSystemCode, ts.ShortName
            ORDER BY r.TaxSystemCode;";

        await using (var cmd = new SqlCommand(snoSql, conn))
        {
            cmd.Parameters.AddWithValue("@from", fromOffset);
            cmd.Parameters.AddWithValue("@to", toOffset);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                var inc = r.GetInt64(2) / 100m;
                var ret = r.GetInt64(3) / 100m;
                result.BySno.Add(new SnoTurnoverRow
                {
                    TaxSystemCode = r.GetInt32(0),
                    TaxSystemName = r.GetString(1),
                    IncomeRub = inc,
                    ReturnRub = ret,
                    NetRevenueRub = inc - ret,
                    ReceiptsCount = r.GetInt32(4)
                });
            }
        }

        // 5. Наличные и безналичные платежи + процентное соотношение
        const string paySql = @"
            SELECT
                rp.PaymentTypeId,
                COALESCE(SUM(
                    CASE WHEN r.OperationType = 1 THEN rp.AmountKopecks
                         WHEN r.OperationType = 2 THEN -rp.AmountKopecks
                         ELSE 0 END), 0)
            FROM dbo.ReceiptPayments rp
            JOIN dbo.Receipts r ON r.Id = rp.ReceiptId
            WHERE r.IssuedAt BETWEEN @from AND @to
            GROUP BY rp.PaymentTypeId;";

        await using (var cmd = new SqlCommand(paySql, conn))
        {
            cmd.Parameters.AddWithValue("@from", fromOffset);
            cmd.Parameters.AddWithValue("@to", toOffset);
            await using var r = await cmd.ExecuteReaderAsync();
            while (await r.ReadAsync())
            {
                int typeId = r.GetInt32(0);
                decimal amount = r.GetInt64(1) / 100m;
                if (typeId == 1) result.CashRub += amount;
                else if (typeId == 2) result.CashlessRub += amount;
                else result.OtherPaymentsRub += amount;
            }
        }

        decimal totalPay = result.CashRub + result.CashlessRub + result.OtherPaymentsRub;
        if (totalPay > 0)
        {
            result.CashPercent = Math.Round((double)(result.CashRub / totalPay * 100m), 1);
            result.CashlessPercent = Math.Round((double)(result.CashlessRub / totalPay * 100m), 1);
        }

        // 6. Контроль пользовательских лимитов
        const string limitsSql = @"
            SELECT
                l.Id, l.Name, l.TaxSystemCode, COALESCE(ts.ShortName, N'Все СНО'),
                l.PeriodType, l.LimitAmountKopecks, l.WarningThresholdPercent
            FROM dbo.UserControlLimits l
            LEFT JOIN dbo.TaxSystems ts ON ts.Code = l.TaxSystemCode
            WHERE l.IsActive = 1;";

        var rawLimits = new List<ControlLimitStatus>();
        await using (var cmd = new SqlCommand(limitsSql, conn))
        await using (var r = await cmd.ExecuteReaderAsync())
        {
            while (await r.ReadAsync())
            {
                rawLimits.Add(new ControlLimitStatus
                {
                    Id = r.GetInt32(0),
                    Name = r.GetString(1),
                    TaxSystemCode = r.IsDBNull(2) ? null : r.GetInt32(2),
                    TaxSystemName = r.GetString(3),
                    PeriodType = r.GetString(4),
                    LimitRub = r.GetInt64(5) / 100m,
                    WarningPercent = r.GetInt32(6)
                });
            }
        }

        foreach (var lim in rawLimits)
        {
            var lFrom = lim.PeriodType == "Year" ? yearStart : fromOffset;
            var lTo = lim.PeriodType == "Year" ? yearEnd : toOffset;

            const string checkLimitSql = @"
                SELECT COALESCE(SUM(
                    CASE WHEN OperationType = 1 THEN TotalAmountKopecks
                         WHEN OperationType = 2 THEN -TotalAmountKopecks
                         ELSE 0 END), 0)
                FROM dbo.Receipts
                WHERE IssuedAt BETWEEN @lFrom AND @lTo
                AND (@sno IS NULL OR TaxSystemCode = @sno);";

            await using var cmd = new SqlCommand(checkLimitSql, conn);
            cmd.Parameters.AddWithValue("@lFrom", lFrom);
            cmd.Parameters.AddWithValue("@lTo", lTo);
            cmd.Parameters.AddWithValue("@sno", (object?)lim.TaxSystemCode ?? DBNull.Value);
            var turnoverKopecks = (long)(await cmd.ExecuteScalarAsync() ?? 0L);
            lim.CurrentTurnoverRub = turnoverKopecks / 100m;
            result.Limits.Add(lim);
        }

        return result;
    }

    public async Task SaveLimitAsync(string name, int? taxSystemCode, string periodType, decimal limitRub, int warningPercent)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();
        const string insertSql = @"
            INSERT INTO dbo.UserControlLimits (Name, TaxSystemCode, PeriodType, LimitAmountKopecks, WarningThresholdPercent)
            VALUES (@name, @sno, @period, @kopecks, @warn);";
        await using var cmd = new SqlCommand(insertSql, conn);
        cmd.Parameters.AddWithValue("@name", name);
        cmd.Parameters.AddWithValue("@sno", (object?)taxSystemCode ?? DBNull.Value);
        cmd.Parameters.AddWithValue("@period", periodType);
        cmd.Parameters.AddWithValue("@kopecks", (long)Math.Round(limitRub * 100m));
        cmd.Parameters.AddWithValue("@warn", warningPercent);
        await cmd.ExecuteNonQueryAsync();
    }
}