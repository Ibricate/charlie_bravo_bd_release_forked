using System;
using System.IO;
using System.Text;
using System.Threading.Tasks;

namespace charlie_bravo_bd.Analytics;

public class AnalyticsExportService
{
    public AnalyticsExportService(string _ = "")
    {
    }

    public async Task ExportToCsvAndSaveSnapshotAsync(
        AnalyticsDashboardData data,
        DateTime dateFrom,
        DateTime dateTo,
        string filePath)
    {
        var sb = new StringBuilder();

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

        sb.AppendLine("Контроль лимитов;СНО;Лимит, руб.;Освоено, руб.;Остаток, руб.;Освоено, %;Статус");
        foreach (var lim in data.Limits)
        {
            sb.AppendLine(
                $"{Escape(lim.Name)};{Escape(lim.TaxSystemName)};{lim.LimitRub:F2};" +
                $"{lim.CurrentTurnoverRub:F2};{lim.RemainingRub:F2};{lim.UsedPercent:F2};{Escape(lim.StatusText)}");
        }
        sb.AppendLine();

        sb.AppendLine("Период;Доля, %;Приход, руб.;Возвраты, руб.;Чистая выручка, руб.;Количество чеков");
        foreach (var m in data.ChartRows)
        {
            sb.AppendLine(
                $"{Escape(m.PeriodLabel)};{m.SharePercent:F1};{m.IncomeRub:F2};{m.ReturnRub:F2};{m.NetRevenueRub:F2};{m.ReceiptsCount}");
        }

        sb.AppendLine("СНО;Приход, руб.;Возвраты, руб.;Чистая выручка, руб.;Количество чеков");
        foreach (var s in data.BySno)
        {
            sb.AppendLine(
                $"{Escape(s.TaxSystemName)};{s.IncomeRub:F2};{s.ReturnRub:F2};{s.NetRevenueRub:F2};{s.ReceiptsCount}");
        }

        await File.WriteAllTextAsync(filePath, sb.ToString(), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Escape(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (text.Contains(';') || text.Contains('"') || text.Contains('\n'))
            return $"\"{text.Replace("\"", "\"\"")}\"";
        return text;
    }
}