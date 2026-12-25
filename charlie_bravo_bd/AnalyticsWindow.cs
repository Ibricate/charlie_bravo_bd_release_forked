using System;
using System.Globalization;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using Microsoft.Win32;
using charlie_bravo_bd.Analytics;

namespace charlie_bravo_bd;

public class AnalyticsWindow : Window
{
    private readonly AnalyticsService _service;
    private readonly AnalyticsExportService _exportService;
    private AnalyticsDashboardData? _currentData;

    private readonly DatePicker _dpFrom = new() { Width = 130, Margin = new Thickness(0, 0, 12, 0) };
    private readonly DatePicker _dpTo = new() { Width = 130, Margin = new Thickness(0, 0, 16, 0) };

    private readonly TextBlock _txtPeriodTurnover = new() { Text = "0,00 руб.", FontSize = 20, FontWeight = FontWeights.Bold };
    private readonly TextBlock _txtYearLabel = new() { Text = "Оборот за год", Foreground = Brushes.Gray };
    private readonly TextBlock _txtYearTurnover = new() { Text = "0,00 руб.", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.DarkBlue };
    private readonly TextBlock _txtCash = new() { Text = "0,00 руб. (0%)", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brushes.DarkGreen };
    private readonly TextBlock _txtCashless = new() { Text = "0,00 руб. (0%)", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brushes.Purple };

    private readonly TextBox _tbLimitName = new() { Width = 180, Margin = new Thickness(0, 0, 8, 0), Text = "Лимит выручки" };
    private readonly ComboBox _cbLimitSno = new() { Width = 140, Margin = new Thickness(0, 0, 8, 0) };
    private readonly ComboBox _cbLimitPeriod = new() { Width = 150, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox _tbLimitAmount = new() { Width = 120, Margin = new Thickness(0, 0, 8, 0), Text = "60000000" };
    private readonly TextBox _tbWarnPercent = new() { Width = 55, Margin = new Thickness(0, 0, 8, 0), Text = "80" };

    private readonly StackPanel _limitsPanel = new();
    private readonly StackPanel _chartPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Height = 190 };
    private readonly DataGrid _dgMonths = new() { AutoGenerateColumns = false, IsReadOnly = true, Height = 180 };
    private readonly DataGrid _dgSno = new() { AutoGenerateColumns = false, IsReadOnly = true, Height = 180 };

    public AnalyticsWindow(string connectionString = "")
    {
        Title = "Аналитика оборотов и контроль лимитов (Charlie)";
        Width = 1120;
        Height = 760;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;

        _service = new AnalyticsService(connectionString);
        _exportService = new AnalyticsExportService(connectionString);

        _dpFrom.SelectedDate = new DateTime(2026, 1, 1);
        _dpTo.SelectedDate = new DateTime(2026, 12, 31);

        BuildUi();

        Loaded += async (_, _) => await SafeRefreshAsync();
    }

    private void BuildUi()
    {
        var root = new StackPanel { Margin = new Thickness(16) };

        // 1. Панель фильтров и кнопок
        var topPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        topPanel.Children.Add(new TextBlock { Text = "Период с:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.SemiBold });
        topPanel.Children.Add(_dpFrom);
        topPanel.Children.Add(new TextBlock { Text = "по:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0), FontWeight = FontWeights.SemiBold });
        topPanel.Children.Add(_dpTo);

        var btnRefresh = new Button { Content = "Рассчитать показатели", Padding = new Thickness(14, 5, 14, 5), Background = Brushes.RoyalBlue, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        btnRefresh.Click += async (_, _) => await SafeRefreshAsync();
        topPanel.Children.Add(btnRefresh);

        var btnExport = new Button { Content = "Экспорт отчёта (CSV)", Padding = new Thickness(14, 5, 14, 5), Margin = new Thickness(10, 0, 0, 0), Background = Brushes.SeaGreen, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        btnExport.Click += BtnExport_Click;
        topPanel.Children.Add(btnExport);

        root.Children.Add(new Border { Background = Brushes.WhiteSmoke, Padding = new Thickness(12), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 12), Child = topPanel });

        // 2. Карточки показателей
        var cardsGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        cardsGrid.Children.Add(MakeCard(new TextBlock { Text = "Чистый оборот за период", Foreground = Brushes.Gray }, _txtPeriodTurnover));
        cardsGrid.Children.Add(MakeCard(_txtYearLabel, _txtYearTurnover));
        cardsGrid.Children.Add(MakeCard(new TextBlock { Text = "Наличные платежи", Foreground = Brushes.Gray }, _txtCash));
        cardsGrid.Children.Add(MakeCard(new TextBlock { Text = "Безналичные платежи", Foreground = Brushes.Gray }, _txtCashless));
        root.Children.Add(cardsGrid);

        // 3. Лимиты
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "Все СНО", Tag = "" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "ОСН", Tag = "1" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "УСН доход", Tag = "2" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "УСН доход-расход", Tag = "4" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "ЕСХН", Tag = "16" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "ПСН (Патент)", Tag = "32" });
        _cbLimitSno.SelectedIndex = 0;

        _cbLimitPeriod.Items.Add(new ComboBoxItem { Content = "Календарный год", Tag = "Year" });
        _cbLimitPeriod.Items.Add(new ComboBoxItem { Content = "Выбранный период", Tag = "CustomPeriod" });
        _cbLimitPeriod.SelectedIndex = 0;

        var limitForm = new WrapPanel { Margin = new Thickness(0, 0, 0, 10) };
        limitForm.Children.Add(_tbLimitName);
        limitForm.Children.Add(_cbLimitSno);
        limitForm.Children.Add(_cbLimitPeriod);
        limitForm.Children.Add(_tbLimitAmount);
        limitForm.Children.Add(_tbWarnPercent);

        var btnAddLimit = new Button { Content = "+ Добавить лимит", Padding = new Thickness(10, 3, 10, 3) };
        btnAddLimit.Click += BtnAddLimit_Click;
        limitForm.Children.Add(btnAddLimit);

        var limitsContainer = new StackPanel();
        limitsContainer.Children.Add(limitForm);
        limitsContainer.Children.Add(_limitsPanel);
        root.Children.Add(new GroupBox { Header = "Контрольные лимиты и приближение к порогам", Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 12), Content = limitsContainer });

        // 4. Диаграмма динамики выручки
        root.Children.Add(new GroupBox { Header = "Диаграмма динамики чистой выручки по месяцам", Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 12), Content = _chartPanel });

        // 5. Таблицы агрегации
        SetupGrids();
        var tablesGrid = new Grid();
        tablesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tablesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        tablesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var gbMonths = new GroupBox { Header = "Агрегация оборота по месяцам", Padding = new Thickness(6), Content = _dgMonths };
        Grid.SetColumn(gbMonths, 0);
        var gbSno = new GroupBox { Header = "Агрегация оборота по СНО", Padding = new Thickness(6), Content = _dgSno };
        Grid.SetColumn(gbSno, 2);

        tablesGrid.Children.Add(gbMonths);
        tablesGrid.Children.Add(gbSno);
        root.Children.Add(tablesGrid);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
    }

    private static Border MakeCard(TextBlock title, TextBlock value)
    {
        var sp = new StackPanel();
        sp.Children.Add(title);
        value.Margin = new Thickness(0, 4, 0, 0);
        sp.Children.Add(value);
        return new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(6), Padding = new Thickness(12), Margin = new Thickness(4, 0, 4, 0), Child = sp };
    }

    private void SetupGrids()
    {
        _dgMonths.Columns.Add(new DataGridTextColumn { Header = "Месяц", Binding = new Binding("MonthLabel"), Width = 80 });
        _dgMonths.Columns.Add(new DataGridTextColumn { Header = "Приход", Binding = new Binding("IncomeRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgMonths.Columns.Add(new DataGridTextColumn { Header = "Возвраты", Binding = new Binding("ReturnRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgMonths.Columns.Add(new DataGridTextColumn { Header = "Чистая выручка", Binding = new Binding("NetRevenueRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgMonths.Columns.Add(new DataGridTextColumn { Header = "Чеков", Binding = new Binding("ReceiptsCount"), Width = 65 });

        _dgSno.Columns.Add(new DataGridTextColumn { Header = "СНО", Binding = new Binding("TaxSystemName"), Width = 110 });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Приход", Binding = new Binding("IncomeRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Возвраты", Binding = new Binding("ReturnRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Чистая выручка", Binding = new Binding("NetRevenueRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Чеков", Binding = new Binding("ReceiptsCount"), Width = 65 });
    }

    private async Task SafeRefreshAsync()
    {
        try
        {
            var from = _dpFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1);
            var to = _dpTo.SelectedDate ?? DateTime.Today;

            _currentData = await _service.LoadDashboardAsync(from, to);

            _txtPeriodTurnover.Text = $"{_currentData.PeriodNetTurnoverRub:N2} руб.";
            _txtYearLabel.Text = $"Оборот за {_currentData.SelectedYear} год";
            _txtYearTurnover.Text = $"{_currentData.YearNetTurnoverRub:N2} руб.";
            _txtCash.Text = $"{_currentData.CashRub:N2} руб. ({_currentData.CashPercent}%)";
            _txtCashless.Text = $"{_currentData.CashlessRub:N2} руб. ({_currentData.CashlessPercent}%)";

            RenderLimits();
            RenderChart();

            _dgMonths.ItemsSource = _currentData.ByMonths;
            _dgSno.ItemsSource = _currentData.BySno;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка расчёта аналитики: {ex.Message}", "Аналитика", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void RenderLimits()
    {
        _limitsPanel.Children.Clear();
        if (_currentData == null) return;

        foreach (var lim in _currentData.Limits)
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.5, GridUnitType.Star) });

            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = lim.Name, FontWeight = FontWeights.Bold });
            left.Children.Add(new TextBlock { Text = $"{lim.TaxSystemName} | Лимит: {lim.LimitRub:N2} руб.", Foreground = Brushes.Gray, FontSize = 12 });
            Grid.SetColumn(left, 0);

            var center = new StackPanel { Margin = new Thickness(10, 0, 10, 0) };
            center.Children.Add(new ProgressBar { Value = lim.ClampedPercent, Maximum = 100, Height = 16 });
            center.Children.Add(new TextBlock { Text = $"Освоено: {lim.CurrentTurnoverRub:N2} руб. ({lim.UsedPercent}%)", FontSize = 12, Margin = new Thickness(0, 2, 0, 0) });
            Grid.SetColumn(center, 1);

            var right = new StackPanel { HorizontalAlignment = HorizontalAlignment.Right };
            right.Children.Add(new TextBlock { Text = lim.StatusText, FontWeight = FontWeights.Bold, Foreground = lim.CurrentTurnoverRub > lim.LimitRub ? Brushes.Red : Brushes.DarkGreen });
            right.Children.Add(new TextBlock { Text = $"Остаток: {lim.RemainingRub:N2} руб.", FontSize = 12, Foreground = Brushes.DimGray });
            Grid.SetColumn(right, 2);

            row.Children.Add(left);
            row.Children.Add(center);
            row.Children.Add(right);

            _limitsPanel.Children.Add(new Border { BorderBrush = Brushes.LightGray, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(4), Padding = new Thickness(8), Margin = new Thickness(0, 0, 0, 6), Child = row });
        }
    }

    private void RenderChart()
    {
        _chartPanel.Children.Clear();
        if (_currentData == null) return;

        foreach (var m in _currentData.ByMonths)
        {
            var bar = new StackPanel { Width = 82, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Bottom };
            bar.Children.Add(new TextBlock { Text = $"{m.NetRevenueRub:N0}", FontSize = 11, HorizontalAlignment = HorizontalAlignment.Center });
            bar.Children.Add(new Border { Background = Brushes.DodgerBlue, Height = m.BarHeight, Width = 38, CornerRadius = new CornerRadius(3, 3, 0, 0), Margin = new Thickness(0, 4, 0, 4) });
            bar.Children.Add(new TextBlock { Text = m.MonthLabel, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
            _chartPanel.Children.Add(bar);
        }
    }

    private async void BtnAddLimit_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (!decimal.TryParse(_tbLimitAmount.Text.Replace(',', '.'), NumberStyles.Any, CultureInfo.InvariantCulture, out var limitRub) || limitRub <= 0)
            {
                MessageBox.Show("Введите корректную сумму лимита в рублях.");
                return;
            }

            int warn = int.TryParse(_tbWarnPercent.Text, out var w) ? Math.Clamp(w, 1, 100) : 80;
            var snoTag = (_cbLimitSno.SelectedItem as ComboBoxItem)?.Tag?.ToString();
            int? snoCode = int.TryParse(snoTag, out var code) ? code : null;
            var periodType = (_cbLimitPeriod.SelectedItem as ComboBoxItem)?.Tag?.ToString() ?? "Year";

            await _service.SaveLimitAsync(_tbLimitName.Text.Trim(), snoCode, periodType, limitRub, warn);
            await SafeRefreshAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка при добавлении лимита: {ex.Message}");
        }
    }

    private async void BtnExport_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_currentData == null)
                await SafeRefreshAsync();

            var from = _dpFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1);
            var to = _dpTo.SelectedDate ?? DateTime.Today;

            var dialog = new SaveFileDialog
            {
                Title = "Сохранить отчёт аналитики",
                Filter = "CSV файл (Excel)|*.csv",
                FileName = $"Charlie_Report_{from:yyyyMMdd}_{to:yyyyMMdd}.csv"
            };
            if (dialog.ShowDialog() != true)
                return;

            await _exportService.ExportToCsvAndSaveSnapshotAsync(_currentData!, from, to, dialog.FileName);
            MessageBox.Show("Отчёт выгружен в CSV для Excel.", "Экспорт завершён");
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка при экспорте: {ex.Message}");
        }
    }
}