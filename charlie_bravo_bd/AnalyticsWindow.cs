using System;
using System.Globalization;
using System.Linq;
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
    private bool _suppressFilterEvents;

    private readonly ComboBox _cbMode = new() { Width = 150, Margin = new Thickness(0, 0, 10, 0) };
    private readonly ComboBox _cbYear = new() { Width = 85, Margin = new Thickness(0, 0, 10, 0) };
    private readonly ComboBox _cbShop = new() { Width = 190, Margin = new Thickness(0, 0, 10, 0) };
    private readonly ComboBox _cbCashbox = new() { Width = 190, Margin = new Thickness(0, 0, 14, 0) };

    private readonly TextBlock _txtYearLabel = new() { Text = "Общий показатель за год", Foreground = Brushes.Gray };
    private readonly TextBlock _txtYearTurnover = new() { Text = "0,00 руб.", FontSize = 20, FontWeight = FontWeights.Bold, Foreground = Brushes.DarkBlue };
    private readonly TextBlock _txtPeriodLabel = new() { Text = "Выручка за выбранный срез", Foreground = Brushes.Gray };
    private readonly TextBlock _txtPeriodTurnover = new() { Text = "0,00 руб.", FontSize = 20, FontWeight = FontWeights.Bold };
    private readonly TextBlock _txtCash = new() { Text = "0,00 руб. (0%)", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brushes.DarkGreen };
    private readonly TextBlock _txtCashless = new() { Text = "0,00 руб. (0%)", FontSize = 18, FontWeight = FontWeights.Bold, Foreground = Brushes.Purple };

    private readonly ColumnDefinition _colCashBar = new() { Width = new GridLength(1, GridUnitType.Star) };
    private readonly ColumnDefinition _colCashlessBar = new() { Width = new GridLength(1, GridUnitType.Star) };
    private readonly TextBlock _txtCashBarLabel = new() { Text = "Наличные: 0%", Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
    private readonly TextBlock _txtCashlessBarLabel = new() { Text = "Безналичные: 0%", Foreground = Brushes.White, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };

    private readonly TextBox _tbLimitName = new() { Width = 180, Margin = new Thickness(0, 0, 8, 0), Text = "Лимит выручки" };
    private readonly ComboBox _cbLimitSno = new() { Width = 140, Margin = new Thickness(0, 0, 8, 0) };
    private readonly ComboBox _cbLimitPeriod = new() { Width = 150, Margin = new Thickness(0, 0, 8, 0) };
    private readonly TextBox _tbLimitAmount = new() { Width = 120, Margin = new Thickness(0, 0, 8, 0), Text = "60000000" };
    private readonly TextBox _tbWarnPercent = new() { Width = 55, Margin = new Thickness(0, 0, 8, 0), Text = "80" };

    private readonly StackPanel _limitsPanel = new();
    private readonly GroupBox _gbBarChart = new() { Header = "Диаграмма динамики выручки (доля в % и сумма)", Padding = new Thickness(10), Margin = new Thickness(0, 0, 0, 12) };
    private readonly StackPanel _chartPanel = new() { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Bottom, Height = 205 };
    private readonly DataGrid _dgPeriods = new() { AutoGenerateColumns = false, IsReadOnly = true, Height = 175 };
    private readonly DataGrid _dgSno = new() { AutoGenerateColumns = false, IsReadOnly = true, Height = 175 };

    public AnalyticsWindow(string connectionString = "")
    {
        Title = "Аналитика оборотов и контроль лимитов (Charlie)";
        Width = 1220;
        Height = 820;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Brushes.White;

        _service = new AnalyticsService(connectionString);
        _exportService = new AnalyticsExportService(connectionString);

        InitControls();
        BuildUi();

        _cbMode.SelectionChanged += async (_, _) => { if (!_suppressFilterEvents) await SafeRefreshAsync(); };
        _cbYear.SelectionChanged += async (_, _) => { if (!_suppressFilterEvents) await SafeRefreshAsync(); };
        _cbShop.SelectionChanged += async (_, _) => { if (!_suppressFilterEvents) await SafeRefreshAsync(); };
        _cbCashbox.SelectionChanged += async (_, _) => { if (!_suppressFilterEvents) await SafeRefreshAsync(); };

        Loaded += async (_, _) => await SafeRefreshAsync();
    }

    private void InitControls()
    {
        _cbMode.Items.Add(new ComboBoxItem { Content = "По месяцам", Tag = ChartGroupingMode.ByMonths });
        _cbMode.Items.Add(new ComboBoxItem { Content = "По кварталам", Tag = ChartGroupingMode.ByQuarters });
        _cbMode.Items.Add(new ComboBoxItem { Content = "По годам", Tag = ChartGroupingMode.ByYears });
        _cbMode.SelectedIndex = 0;

        for (int y = 2024; y <= 2028; y++)
            _cbYear.Items.Add(y);
        _cbYear.SelectedItem = 2026;

        _cbShop.Items.Add("Все магазины");
        _cbShop.SelectedIndex = 0;

        _cbCashbox.Items.Add("Все кассы");
        _cbCashbox.SelectedIndex = 0;
    }

    private void BuildUi()
    {
        var root = new StackPanel { Margin = new Thickness(16) };

        // 1. Панель фильтров: Разрез (Годы / Кварталы / Месяцы), Год, Магазин, Касса
        var topPanel = new WrapPanel { VerticalAlignment = VerticalAlignment.Center };
        topPanel.Children.Add(new TextBlock { Text = "Разрез:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0), FontWeight = FontWeights.SemiBold });
        topPanel.Children.Add(_cbMode);

        topPanel.Children.Add(new TextBlock { Text = "Год:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0), FontWeight = FontWeights.SemiBold });
        topPanel.Children.Add(_cbYear);

        topPanel.Children.Add(new TextBlock { Text = "Магазин:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0), FontWeight = FontWeights.SemiBold });
        topPanel.Children.Add(_cbShop);

        topPanel.Children.Add(new TextBlock { Text = "Касса:", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 5, 0), FontWeight = FontWeights.SemiBold });
        topPanel.Children.Add(_cbCashbox);

        var btnRefresh = new Button { Content = "Обновить", Padding = new Thickness(12, 5, 12, 5), Background = Brushes.RoyalBlue, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        btnRefresh.Click += async (_, _) => await SafeRefreshAsync();
        topPanel.Children.Add(btnRefresh);

        var btnExport = new Button { Content = "Экспорт (CSV)", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(8, 0, 0, 0), Background = Brushes.SeaGreen, Foreground = Brushes.White, FontWeight = FontWeights.SemiBold };
        btnExport.Click += BtnExport_Click;
        topPanel.Children.Add(btnExport);

        root.Children.Add(new Border { Background = Brushes.WhiteSmoke, Padding = new Thickness(12), CornerRadius = new CornerRadius(6), Margin = new Thickness(0, 0, 0, 12), Child = topPanel });

        // 2. Карточки итогов (включая общий показатель за год)
        var cardsGrid = new System.Windows.Controls.Primitives.UniformGrid { Columns = 4, Margin = new Thickness(0, 0, 0, 12) };
        cardsGrid.Children.Add(MakeCard(_txtYearLabel, _txtYearTurnover));
        cardsGrid.Children.Add(MakeCard(_txtPeriodLabel, _txtPeriodTurnover));
        cardsGrid.Children.Add(MakeCard(new TextBlock { Text = "Наличные (сумма и %)", Foreground = Brushes.Gray }, _txtCash));
        cardsGrid.Children.Add(MakeCard(new TextBlock { Text = "Безналичные (сумма и %)", Foreground = Brushes.Gray }, _txtCashless));
        root.Children.Add(cardsGrid);

        // 3. Диаграмма соотношения Нал / Безнал (%)
        var ratioGrid = new Grid { Height = 34 };
        ratioGrid.ColumnDefinitions.Add(_colCashBar);
        ratioGrid.ColumnDefinitions.Add(_colCashlessBar);

        var cashBorder = new Border { Background = Brushes.SeaGreen, CornerRadius = new CornerRadius(4, 0, 0, 4), Child = _txtCashBarLabel };
        Grid.SetColumn(cashBorder, 0);
        var cashlessBorder = new Border { Background = Brushes.MediumPurple, CornerRadius = new CornerRadius(0, 4, 4, 0), Child = _txtCashlessBarLabel };
        Grid.SetColumn(cashlessBorder, 1);

        ratioGrid.Children.Add(cashBorder);
        ratioGrid.Children.Add(cashlessBorder);

        root.Children.Add(new GroupBox
        {
            Header = "Соотношение форм оплаты: Наличные / Безналичные (%)",
            Padding = new Thickness(10),
            Margin = new Thickness(0, 0, 0, 12),
            Content = ratioGrid
        });

        // 4. Столбчатая диаграмма с % на каждом столбце
        _gbBarChart.Content = _chartPanel;
        root.Children.Add(_gbBarChart);

        // 5. Лимиты
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "Все СНО", Tag = "" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "ОСН", Tag = "1" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "УСН доход", Tag = "2" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "УСН доход-расход", Tag = "4" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "ЕСХН", Tag = "16" });
        _cbLimitSno.Items.Add(new ComboBoxItem { Content = "ПСН (Патент)", Tag = "32" });
        _cbLimitSno.SelectedIndex = 0;

        _cbLimitPeriod.Items.Add(new ComboBoxItem { Content = "Календарный год", Tag = "Year" });
        _cbLimitPeriod.Items.Add(new ComboBoxItem { Content = "Выбранный срез", Tag = "CustomPeriod" });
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

        // 6. Таблицы
        SetupGrids();
        var tablesGrid = new Grid();
        tablesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        tablesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(12) });
        tablesGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        var gbPeriods = new GroupBox { Header = "Сводка по периодам (с долей в %)", Padding = new Thickness(6), Content = _dgPeriods };
        Grid.SetColumn(gbPeriods, 0);
        var gbSno = new GroupBox { Header = "Сводка по СНО (с долей в %)", Padding = new Thickness(6), Content = _dgSno };
        Grid.SetColumn(gbSno, 2);

        tablesGrid.Children.Add(gbPeriods);
        tablesGrid.Children.Add(gbSno);
        root.Children.Add(tablesGrid);

        Content = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto, Content = root };
    }

    private async Task SafeRefreshAsync()
    {
        try
        {
            int year = _cbYear.SelectedItem is int y ? y : 2026;
            var mode = (_cbMode.SelectedItem as ComboBoxItem)?.Tag is ChartGroupingMode m ? m : ChartGroupingMode.ByMonths;
            string? selectedShop = _cbShop.SelectedItem as string;
            string? selectedCashbox = _cbCashbox.SelectedItem as string;

            _cbYear.IsEnabled = mode != ChartGroupingMode.ByYears;

            _currentData = await _service.LoadDashboardAsync(year, mode, selectedShop, selectedCashbox);

            // Обновляем списки магазинов и касс, сохраняя текущий выбор
            _suppressFilterEvents = true;
            try
            {
                _cbShop.Items.Clear();
                _cbShop.Items.Add("Все магазины");
                foreach (var s in _currentData.AvailableShops) _cbShop.Items.Add(s);
                _cbShop.SelectedItem = !string.IsNullOrEmpty(selectedShop) && _cbShop.Items.Contains(selectedShop) ? selectedShop : "Все магазины";

                _cbCashbox.Items.Clear();
                _cbCashbox.Items.Add("Все кассы");
                foreach (var c in _currentData.AvailableCashboxes) _cbCashbox.Items.Add(c);
                _cbCashbox.SelectedItem = !string.IsNullOrEmpty(selectedCashbox) && _cbCashbox.Items.Contains(selectedCashbox) ? selectedCashbox : "Все кассы";
            }
            finally
            {
                _suppressFilterEvents = false;
            }

            _txtYearLabel.Text = $"Общий показатель за {year} год";
            _txtYearTurnover.Text = $"{_currentData.YearNetTurnoverRub:N2} руб.";
            _txtPeriodLabel.Text = mode == ChartGroupingMode.ByYears ? "Общий итог за все годы" : $"Выручка за {year} год";
            _txtPeriodTurnover.Text = $"{_currentData.PeriodNetTurnoverRub:N2} руб.";
            _txtCash.Text = $"{_currentData.CashRub:N2} руб. ({_currentData.CashPercent}%)";
            _txtCashless.Text = $"{_currentData.CashlessRub:N2} руб. ({_currentData.CashlessPercent}%)";

            double cashW = _currentData.CashPercent > 0 ? _currentData.CashPercent : 0.1;
            double cashlessW = _currentData.CashlessPercent > 0 ? _currentData.CashlessPercent : 0.1;
            if (_currentData.CashPercent == 0 && _currentData.CashlessPercent == 0) { cashW = 1; cashlessW = 1; }
            _colCashBar.Width = new GridLength(cashW, GridUnitType.Star);
            _colCashlessBar.Width = new GridLength(cashlessW, GridUnitType.Star);
            _txtCashBarLabel.Text = $"Наличные: {_currentData.CashPercent}% ({_currentData.CashRub:N2} руб.)";
            _txtCashlessBarLabel.Text = $"Безналичные: {_currentData.CashlessPercent}% ({_currentData.CashlessRub:N2} руб.)";

            _gbBarChart.Header = mode switch
            {
                ChartGroupingMode.ByYears => "Диаграмма выручки по годам (в % от общего оборота)",
                ChartGroupingMode.ByQuarters => $"Диаграмма выручки по кварталам {year} г. (в % от года)",
                _ => $"Диаграмма выручки по месяцам {year} г. (в % от года)"
            };

            RenderLimits();
            RenderChart();

            _dgPeriods.ItemsSource = _currentData.ChartRows;
            _dgSno.ItemsSource = _currentData.BySno;
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Ошибка расчёта аналитики: {ex.Message}", "Аналитика", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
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
        _dgPeriods.Columns.Add(new DataGridTextColumn { Header = "Период", Binding = new Binding("PeriodLabel"), Width = 95 });
        _dgPeriods.Columns.Add(new DataGridTextColumn { Header = "Доля, %", Binding = new Binding("SharePercent") { StringFormat = "{0:F1}%" }, Width = 70 });
        _dgPeriods.Columns.Add(new DataGridTextColumn { Header = "Приход", Binding = new Binding("IncomeRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgPeriods.Columns.Add(new DataGridTextColumn { Header = "Возвраты", Binding = new Binding("ReturnRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgPeriods.Columns.Add(new DataGridTextColumn { Header = "Выручка", Binding = new Binding("NetRevenueRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });

        _dgSno.Columns.Add(new DataGridTextColumn { Header = "СНО", Binding = new Binding("TaxSystemName"), Width = 100 });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Доля, %", Binding = new Binding("SharePercent") { StringFormat = "{0:F1}%" }, Width = 70 });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Приход", Binding = new Binding("IncomeRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Выручка", Binding = new Binding("NetRevenueRub") { StringFormat = "N2" }, Width = new DataGridLength(1, DataGridLengthUnitType.Star) });
        _dgSno.Columns.Add(new DataGridTextColumn { Header = "Чеков", Binding = new Binding("ReceiptsCount"), Width = 60 });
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

        foreach (var item in _currentData.ChartRows)
        {
            var bar = new StackPanel { Width = 100, Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Bottom };
            bar.Children.Add(new TextBlock { Text = $"{item.SharePercent:F1}%", FontSize = 12, FontWeight = FontWeights.Bold, Foreground = Brushes.DarkBlue, HorizontalAlignment = HorizontalAlignment.Center });
            bar.Children.Add(new TextBlock { Text = $"{item.NetRevenueRub:N0}", FontSize = 10, Foreground = Brushes.DimGray, HorizontalAlignment = HorizontalAlignment.Center });
            bar.Children.Add(new Border { Background = Brushes.DodgerBlue, Height = item.BarHeight, Width = 44, CornerRadius = new CornerRadius(3, 3, 0, 0), Margin = new Thickness(0, 4, 0, 4) });
            bar.Children.Add(new TextBlock { Text = item.PeriodLabel, FontSize = 11, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center });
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

            int year = _cbYear.SelectedItem is int y ? y : 2026;
            var from = new DateTime(year, 1, 1);
            var to = new DateTime(year, 12, 31);

            var dialog = new SaveFileDialog
            {
                Title = "Сохранить отчёт аналитики",
                Filter = "CSV файл (Excel)|*.csv",
                FileName = $"Charlie_Analytics_{year}.csv"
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