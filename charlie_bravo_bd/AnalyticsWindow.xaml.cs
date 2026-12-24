using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using charlie_bravo_bd.Analytics;

namespace charlie_bravo_bd;

public partial class AnalyticsWindow : Window
{
    private readonly AnalyticsService _service;
    private readonly AnalyticsExportService _exportService;
    private AnalyticsDashboardData? _currentData;

    public AnalyticsWindow(string connectionString)
    {
        InitializeComponent();
        _service = new AnalyticsService(connectionString);
        _exportService = new AnalyticsExportService(connectionString);

        DpFrom.SelectedDate = new DateTime(2026, 11, 1);
        DpTo.SelectedDate = new DateTime(2026, 11, 30);

        Loaded += async (_, _) => await RefreshDataAsync();
    }

    private async void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        await RefreshDataAsync();
    }

    private async Task RefreshDataAsync()
    {
        var from = DpFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1);
        var to = DpTo.SelectedDate ?? DateTime.Today;

        _currentData = await _service.LoadDashboardAsync(from, to);

        TxtPeriodTurnover.Text = $"{_currentData.PeriodNetTurnoverRub:N2} ₽";
        TxtYearLabel.Text = $"Оборот за {_currentData.SelectedYear} год";
        TxtYearTurnover.Text = $"{_currentData.YearNetTurnoverRub:N2} ₽";
        TxtCash.Text = $"{_currentData.CashRub:N2} ₽ ({_currentData.CashPercent}%)";
        TxtCashless.Text = $"{_currentData.CashlessRub:N2} ₽ ({_currentData.CashlessPercent}%)";

        IcLimits.ItemsSource = _currentData.Limits;
        IcChart.ItemsSource = _currentData.ByMonths;
        DgMonths.ItemsSource = _currentData.ByMonths;
        DgSno.ItemsSource = _currentData.BySno;
    }

    private async void BtnAddLimit_Click(object sender, RoutedEventArgs e)
    {
        if (!decimal.TryParse(TbLimitAmount.Text.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var limitRub) || limitRub <= 0)
        {
            MessageBox.Show("Введите корректную сумму лимита в рублях.");
            return;
        }

        int warn = int.TryParse(TbWarnPercent.Text, out var w) ? Math.Clamp(w, 1, 100) : 80;
        var snoTag = (CbLimitSno.SelectedItem as ComboBoxItem)?.Tag?.ToString();
        int? snoCode = int.TryParse(snoTag, out var code) ? code : null;
        var periodType = (CbLimitPeriod.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Year";

        await _service.SaveLimitAsync(TbLimitName.Text.Trim(), snoCode, periodType, limitRub, warn);
        await RefreshDataAsync();
    }

    private async void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        if (_currentData == null)
            await RefreshDataAsync();

        var from = DpFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1);
        var to = DpTo.SelectedDate ?? DateTime.Today;

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить отчёт аналитики",
            Filter = "CSV файл (Excel)|*.csv",
            FileName = $"Charlie_Report_{from:yyyyMMdd}_{to:yyyyMMdd}.csv"
        };

        if (dialog.ShowDialog() != true)
            return;

        await _exportService.ExportToCsvAndSaveSnapshotAsync(_currentData!, from, to, dialog.FileName);
        MessageBox.Show("Отчёт выгружен в CSV и зафиксирован в таблице SavedReports.", "Экспорт завершён");
    }
}
