using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.Data.SqlClient;

namespace charlie_bravo_bd.Analytics;

public class AnalyticsExportService
{
    private readonly string _connectionString;

    public AnalyticsExportService(string connectionString)
    {
        _connectionString = connectionString;
    }

    public async Task ExportToCsvAndSaveSnapshotAsync(
        AnalyticsDashboardData data,
        DateTime dateFrom,
        DateTime dateTo,
        string filePath)
    {
        var sb = new StringBuilder();

        // 1. Общая сводка за период
        sb.AppendLine("Раздел;Показатель;Значение");
        sb.AppendLine($"Период отчёта;С;{dateFrom:dd.MM.yyyy}");
        sb.AppendLine($"Период отчёта;По;{dateTo:dd.MM.yyyy}");
        sb.AppendLine($"Обороты;Валовый приход, руб.;{data.PeriodIncomeRub:F2}");
        sb.AppendLine($"Обороты;Возвраты прихода, руб.;{data.PeriodReturnRub:F2}");
        sb.AppendLine($"Обороты;Чистый оборот за период, руб.;{data.PeriodNetTurnoverRub:F2}");
        sb.AppendLine($"Обороты;Чистый оборот за {data.SelectedYear} год, руб.;{data.YearNetTurnoverRub:F2}");
        sb.AppendLine($"Оплаты;Наличные, руб.;{data.CashRub:F2}");
        sb.AppendLine($"Оплаты;Доля наличных, %;{data.CashPercent:F1}");
        sb.AppendLine($"Оплаты;Безналичные, руб.;{data.CashlessRub:F2}");
        sb.AppendLine($"Оплаты;Доля безналичных, %;{data.CashlessPercent:F1}");
        sb.AppendLine();

        // 2. Контроль пользовательских лимитов
        sb.AppendLine("Контроль лимитов;СНО;Лимит, руб.;Освоено, руб.;Остаток, руб.;Освоено, %;Статус");
        foreach (var lim in data.Limits)
        {
            sb.AppendLine(
                $"{Escape(lim.Name)};{Escape(lim.TaxSystemName)};{lim.LimitRub:F2};" +
                $"{lim.CurrentTurnoverRub:F2};{lim.RemainingRub:F2};{lim.UsedPercent:F2};{Escape(lim.StatusText)}");
        }
        sb.AppendLine();

        // 3. Агрегация по месяцам
        sb.AppendLine("Месяц;Приход, руб.;Возвраты, руб.;Чистая выручка, руб.;Количество чеков");
        foreach (var m in data.ByMonths)
        {
            sb.AppendLine(
                $"{Escape(m.MonthLabel)};{m.IncomeRub:F2};{m.ReturnRub:F2};{m.NetRevenueRub:F2};{m.ReceiptsCount}");
        }
        sb.AppendLine();

        // 4. Агрегация по СНО
        sb.AppendLine("СНО;Приход, руб.;Возвраты, руб.;Чистая выручка, руб.;Количество чеков");
        foreach (var s in data.BySno)
        {
            sb.AppendLine(
                $"{Escape(s.TaxSystemName)};{s.IncomeRub:F2};{s.ReturnRub:F2};{s.NetRevenueRub:F2};{s.ReceiptsCount}");
        }

        // UTF-8 с BOM обязателен, чтобы Excel корректно открыл кириллицу
        await File.WriteAllTextAsync(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

        // 5. Сохраняем зафиксированный результат отчёта в БД (dbo.SavedReports)
        await SaveReportSnapshotAsync(data, dateFrom, dateTo, filePath);
    }

    private async Task SaveReportSnapshotAsync(
        AnalyticsDashboardData data,
        DateTime dateFrom,
        DateTime dateTo,
        string exportedPath)
    {
        await using var conn = new SqlConnection(_connectionString);
        await conn.OpenAsync();

        // Подсчёт чистого НДС за период из ReceiptVatAmounts (исключая Без НДС=1 и НДС 0%=2)
        const string vatSql = @"
            SELECT COALESCE(SUM(
                CASE WHEN r.OperationType = 1 THEN v.AmountKopecks
                     WHEN r.OperationType = 2 THEN -v.AmountKopecks
                     ELSE 0 END), 0)
            FROM dbo.ReceiptVatAmounts v
            JOIN dbo.Receipts r ON r.Id = v.ReceiptId
            WHERE r.IssuedAt BETWEEN @from AND @to
              AND v.VatRateId NOT IN (1, 2);";

        long totalVatKopecks;
        await using (var vatCmd = new SqlCommand(vatSql, conn))
        {
            vatCmd.Parameters.AddWithValue("@from", new DateTimeOffset(dateFrom.Date, TimeSpan.FromHours(2)));
            vatCmd.Parameters.AddWithValue("@to", new DateTimeOffset(dateTo.Date.AddDays(1).AddTicks(-1), TimeSpan.FromHours(2)));
            totalVatKopecks = (long)(await vatCmd.ExecuteScalarAsync() ?? 0L);
        }

        bool anyLimitExceeded = data.Limits.Any(l => l.CurrentTurnoverRub > l.LimitRub);
        int totalReceipts = data.ByMonths.Sum(m => m.ReceiptsCount);

        const string insertReportSql = @"
            INSERT INTO dbo.SavedReports (
                Title, PeriodStart, PeriodEnd, TaxSystemCode,
                TotalIncomeKopecks, TotalReturnKopecks, NetRevenueKopecks,
                TotalVatKopecks, ReceiptsCount, LimitExceeded, Notes
            )
            VALUES (
                @title, @pStart, @pEnd, NULL,
                @inc, @ret, @net,
                @vat, @cnt, @exceeded, @notes
            );";

        await using var cmd = new SqlCommand(insertReportSql, conn);
        cmd.Parameters.AddWithValue("@title", $"Аналитический отчёт ({dateFrom:dd.MM.yyyy} - {dateTo:dd.MM.yyyy})");
        cmd.Parameters.AddWithValue("@pStart", dateFrom.Date);
        cmd.Parameters.AddWithValue("@pEnd", dateTo.Date);
        cmd.Parameters.AddWithValue("@inc", (long)Math.Round(data.PeriodIncomeRub * 100m));
        cmd.Parameters.AddWithValue("@ret", (long)Math.Round(data.PeriodReturnRub * 100m));
        cmd.Parameters.AddWithValue("@net", (long)Math.Round(data.PeriodNetTurnoverRub * 100m));
        cmd.Parameters.AddWithValue("@vat", totalVatKopecks);
        cmd.Parameters.AddWithValue("@cnt", totalReceipts);
        cmd.Parameters.AddWithValue("@exceeded", anyLimitExceeded);
        cmd.Parameters.AddWithValue("@notes", $"Экспорт CSV: {Path.GetFileName(exportedPath)}");

        await cmd.ExecuteNonQueryAsync();
    }

    private static string Escape(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Contains(';') || text.Contains('"') || text.Contains('\n'))
            return $"\"{text.Replace("\"", "\"\"")}\"";
        return text;
    }
}