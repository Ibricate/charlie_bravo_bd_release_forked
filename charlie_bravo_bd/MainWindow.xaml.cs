using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using charlie_bravo_bd.DataBase;
using CheckControl.Core.Data;
using CheckControl.Core.Export;
using CheckControl.Core.Import;
using CheckControl.Core.Models;
using DataVault.App;
using DataVault.App.ViewModels;
using FileCheck.App;
using FileCheck.App.ViewModels;
using FileCheck.Core.Models;
using FiscalImport.App;
using FiscalImport.App.ViewModels;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;
using charlie_bravo_bd.Analytics;

namespace charlie_bravo_bd;

public partial class MainWindow : Window
{
    private readonly CheckControlDbContextFactory _factory;
    private readonly ImportService _importService;
    private readonly ErrorReceiptExportService _exportService;

    private FileCheckViewModel? _fileCheck;
    private FiscalImportViewModel? _fiscalImport;
    private DataVaultViewModel? _dataVault;

    private bool _suppressPackageSelection;
    private bool _suppressIpSelectionSync;
    private bool _isImporting;
    private bool _isExporting;

    public MainWindow()
    {
        InitializeComponent();

        DpExportFrom.SelectedDate = new DateTime(2026, 11, 1);
        DpExportTo.SelectedDate = new DateTime(2026, 11, 30);

        _factory = new CheckControlDbContextFactory(
            CommonDatabase.CreateOptions<CheckControlDbContext>());
        _importService = new ImportService(_factory);
        _exportService = new ErrorReceiptExportService(_factory);

        TxtDbPath.Text = "БД: " + CommonDatabase.DatabasePath;
        TxtDbPath.ToolTip = CommonDatabase.DatabasePath;

        RefreshAll();
        InitializeModules();

    }

    private readonly string _analyticsConnectionString =
        @"Server=(localdb)\MSSQLLocalDB;Database=CharlieFinanceDb;Trusted_Connection=True;TrustServerCertificate=True;";

    private void BtnOpenAnalytics_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var analyticsWindow = new AnalyticsWindow(_analyticsConnectionString)
            {
                Owner = this
            };
            analyticsWindow.Show();
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                ex.InnerException?.Message ?? ex.Message,
                "Ошибка открытия окна аналитики",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    private async void BtnExportTab_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var dateFrom = DpExportFrom.SelectedDate ?? new DateTime(DateTime.Today.Year, 1, 1);
            var dateTo = DpExportTo.SelectedDate ?? DateTime.Today;

            if (dateFrom > dateTo)
            {
                MessageBox.Show("Дата начала периода не может быть позже даты окончания.", "Проверка периода");
                return;
            }

            var dialog = new SaveFileDialog
            {
                Title = "Сохранить отчёт из БД",
                Filter = "CSV файл (Excel)|*.csv",
                FileName = $"Charlie_Report_{dateFrom:yyyyMMdd}_{dateTo:yyyyMMdd}.csv"
            };

            if (dialog.ShowDialog() != true)
                return;

            TxtExportStatus.Text = "Формирование отчёта...";

            var analyticsService = new AnalyticsService(_analyticsConnectionString);
            var exportService = new AnalyticsExportService(_analyticsConnectionString);

            var data = await analyticsService.LoadDashboardAsync(dateFrom.Year, ChartGroupingMode.ByMonths);
            await exportService.ExportToCsvAndSaveSnapshotAsync(data, dateFrom, dateTo, dialog.FileName);

            TxtExportStatus.Text = $"Готово: отчёт за {dateFrom:dd.MM.yyyy} — {dateTo:dd.MM.yyyy} сохранён в {dialog.FileName}.";
        }
        catch (Exception ex)
        {
            TxtExportStatus.Text = string.Empty;
            MessageBox.Show($"Ошибка при экспорте: {ex.Message}", "Ошибка", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }


    /// <summary>
    /// Подключает WPF-компоненты модулей к вкладкам главного окна.
    /// Все они работают с общей БД <see cref="CommonDatabase.DatabasePath"/>,
    /// схема которой уже создана в <see cref="App.OnStartup"/>.
    /// </summary>
    private void InitializeModules()
    {
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");

        try
        {
            var view = FileCheckBootstrapper.CreateView(new FileCheckOptions
            {
                DatabasePath = CommonDatabase.DatabasePath,
                SamplesDirectory = Path.Combine(samples, "FileCheck"),
                EnsureDatabaseCreated = false,
                SeedBuiltInProfiles = false,
                SeedDemoOnFirstRun = false
            });
            _fileCheck = view.ViewModel;
            FileCheckHost.Content = view;
        }
        catch (Exception ex)
        {
            FileCheckHost.Content = CreateModuleError("FileCheck", ex);
        }

        try
        {
            var view = FiscalImportBootstrapper.CreateView(new FiscalImportOptions
            {
                DatabasePath = CommonDatabase.DatabasePath,
                SamplesDirectory = samples,
                EnsureDatabaseCreated = false,
                SeedDemoOnFirstRun = false
            });
            _fiscalImport = view.ViewModel;
            FiscalImportHost.Content = view;
        }
        catch (Exception ex)
        {
            FiscalImportHost.Content = CreateModuleError("FiscalImport", ex);
        }

        try
        {
            var view = DataVaultBootstrapper.CreateView(new DataVaultOptions
            {
                DatabasePath = CommonDatabase.DatabasePath,
                SamplesDirectory = Path.Combine(samples, "DataVault"),
                EnsureDatabaseCreated = false,
                SeedDemoOnFirstRun = false
            });
            _dataVault = view.ViewModel;
            DataVaultHost.Content = view;
        }
        catch (Exception ex)
        {
            DataVaultHost.Content = CreateModuleError("DataVault", ex);
        }
    }

    private static TextBlock CreateModuleError(string moduleName, Exception ex)
    {
        return new TextBlock
        {
            Margin = new Thickness(16),
            TextWrapping = TextWrapping.Wrap,
            Text = $"Не удалось загрузить модуль {moduleName}.{Environment.NewLine}{Environment.NewLine}{ex}"
        };
    }

    private readonly IpFilterService _ipFilterService = new();
    private FilterEvaluationResult? _lastFilterResult;

    private CheckBox[] AllVatCheckBoxes => new[]
{
        ChkVat0, ChkVat5, ChkVat7, ChkVat10, ChkVat20, ChkVat22,
        ChkVat5_105, ChkVat7_107, ChkVat10_110, ChkVat20_120, ChkVat22_122
    };

    private bool _suppressVatCheckboxSync;

    private void ChkVatRate_Click(object sender, RoutedEventArgs e)
    {
        if (_suppressVatCheckboxSync) return;

        // Если нажали на любой процент НДС и поставили галочку —
        // автоматически включаем главную галочку "ИП является плательщиком НДС"
        if (sender is CheckBox cb && cb.IsChecked == true)
        {
            _suppressVatCheckboxSync = true;
            try
            {
                ChkIsVatPayer.IsChecked = true;
            }
            finally
            {
                _suppressVatCheckboxSync = false;
            }
        }
    }

    private void ChkIsVatPayer_Unchecked(object sender, RoutedEventArgs e)
    {
        if (_suppressVatCheckboxSync) return;

        // Снимаем все ставки НДС без повторного срабатывания событий
        _suppressVatCheckboxSync = true;
        try
        {
            foreach (var cb in AllVatCheckBoxes)
            {
                cb.IsChecked = false;
            }
        }
        finally
        {
            _suppressVatCheckboxSync = false;
        }
    }

    private List<string> GetCheckedVatRates()
    {
        return AllVatCheckBoxes
            .Where(cb => cb.IsChecked == true && cb.Tag != null)
            .Select(cb => cb.Tag.ToString()!)
            .ToList();
    }

    private IpProfileConfig BuildCurrentIpProfile()
    {
        bool isVatPayer = ChkIsVatPayer.IsChecked == true;
        var allowedRates = isVatPayer ? GetCheckedVatRates() : new List<string>();

        return new IpProfileConfig
        {
            Inn = TbProfileInn.Text.Trim(),
            IpName = TbProfileName.Text.Trim(),
            IsVatPayer = isVatPayer,
            AllowedSnos = GetCheckedSnos().ToList(),
            AllowedVatRates = allowedRates
        };
    }


    private HashSet<string> GetCheckedSnos()
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        if (ChkSnoPsn.IsChecked == true) set.Add("ПСН");
        if (ChkSnoUsnIncome.IsChecked == true) set.Add("УСН доход");
        if (ChkSnoUsnDiff.IsChecked == true) set.Add("УСН доход-расход");
        if (ChkSnoOsn.IsChecked == true) set.Add("ОСН");
        if (ChkSnoEshn.IsChecked == true) set.Add("ЕСХН");
        return set;
    }

    private void SetCheckedSnos(IEnumerable<string> snos)
    {
        var set = new HashSet<string>(snos, StringComparer.Ordinal);
        ChkSnoPsn.IsChecked = set.Contains("ПСН");
        ChkSnoUsnIncome.IsChecked = set.Contains("УСН доход");
        ChkSnoUsnDiff.IsChecked = set.Contains("УСН доход-расход");
        ChkSnoOsn.IsChecked = set.Contains("ОСН");
        ChkSnoEshn.IsChecked = set.Contains("ЕСХН");
    }

    private void SetCheckedVatRates(IEnumerable<string> rates)
    {
        var set = new HashSet<string>(rates, StringComparer.Ordinal);
        foreach (var cb in AllVatCheckBoxes)
        {
            cb.IsChecked = cb.Tag is not null && set.Contains(cb.Tag.ToString()!);
        }
    }

    private void SetIpStatus(string message)
    {
        TxtIpStatus.Text = message;
        TxtStatus.Text = message;
    }

    private void BtnLoadIpProfile_Click(object sender, RoutedEventArgs e)
    {
        var inn = IpFilterService.NormalizeInn(TbProfileInn.Text);
        var profile = _ipFilterService.FindProfileByInn(inn);
        if (profile is null)
        {
            SetIpStatus($"Профиль ИП для ИНН «{TbProfileInn.Text.Trim()}» не найден. Заполните параметры и нажмите «Сохранить профиль ИП».");
            return;
        }

        TbProfileInn.Text = profile.Inn;
        TbProfileName.Text = profile.IpName;
        ChkIsVatPayer.IsChecked = profile.IsVatPayer;
        SetCheckedSnos(profile.AllowedSnos);
        SetCheckedVatRates(profile.AllowedVatRates);
        ApplyIpFilters();
        SetIpStatus($"Загружен профиль ИП «{profile.IpName}» (ИНН {profile.Inn}) и применён к проверке.");
    }

    private void ReceiptLink_RequestNavigate(object sender, System.Windows.Navigation.RequestNavigateEventArgs e)
    {
        var uri = e.Uri;
        e.Handled = true;
        if (uri is null || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            return;
        }

        try
        {
            Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            MessageBox.Show("Не удалось открыть ссылку на чек: " + ex.Message, "Ссылка на чек",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void BtnSaveIpProfile_Click(object sender, RoutedEventArgs e)
    {
        var profile = BuildCurrentIpProfile();
        if (string.IsNullOrWhiteSpace(profile.Inn))
        {
            MessageBox.Show("Укажите ИНН предпринимателя для сохранения профиля.", "Профиль ИП");
            return;
        }
        _ipFilterService.UpsertProfile(profile);
        ApplyIpFilters();
        SetIpStatus($"Профиль ИП (ИНН {profile.Inn}) сохранён и применён к проверке.");
    }

    private void BtnApplyIpFilters_Click(object sender, RoutedEventArgs e) => ApplyIpFilters();

    private void ApplyIpFilters()
    {
        _suppressIpSelectionSync = true;
        try
        {
            ApplyIpFiltersCore();
        }
        finally
        {
            _suppressIpSelectionSync = false;
        }
    }

    private void ApplyIpFiltersCore()
    {
        var selectedIp = GridIpGroups.SelectedItem as IpGroupSummary;
        var selectedCashbox = GridCashboxGroups.SelectedItem as CashboxGroupSummary;

        var profile = BuildCurrentIpProfile();
        _lastFilterResult = _ipFilterService.Evaluate(profile, GetCheckedSnos(), ChkOnlyErrors.IsChecked == true);

        GridIpGroups.ItemsSource = _lastFilterResult.IpGroups;
        GridCashboxGroups.ItemsSource = _lastFilterResult.CashboxGroups;

        GridIpGroups.SelectedItem = selectedIp is null
            ? null
            : _lastFilterResult.IpGroups.FirstOrDefault(g => g.IpInn == selectedIp.IpInn && g.IpName == selectedIp.IpName);
        GridCashboxGroups.SelectedItem = selectedCashbox is null
            ? null
            : _lastFilterResult.CashboxGroups.FirstOrDefault(g => g.CashRegisterName == selectedCashbox.CashRegisterName
                                                                  && g.IpName == selectedCashbox.IpName);

        if (GridIpGroups.SelectedItem is IpGroupSummary ipGroup)
        {
            GridIpReceipts.ItemsSource = _lastFilterResult.AllRows
                .Where(r => r.IpName == ipGroup.IpName && r.IpInn == ipGroup.IpInn)
                .ToList();
        }
        else
        {
            GridIpReceipts.ItemsSource = _lastFilterResult.AllRows;
        }

        if (GridCashboxGroups.SelectedItem is CashboxGroupSummary cashGroup)
        {
            GridCashboxReceipts.ItemsSource = _lastFilterResult.AllRows
                .Where(r => r.CashRegisterName == cashGroup.CashRegisterName)
                .ToList();
        }
        else
        {
            GridCashboxReceipts.ItemsSource = _lastFilterResult.AllRows;
        }

        var duplicates = _lastFilterResult.AllRows.Count(r => r.IsDuplicate);
        TxtIpTotalCount.Text = _lastFilterResult.AllRows.Count.ToString();
        TxtIpErrorsCount.Text = _lastFilterResult.ErrorRows.Count.ToString();
        TxtIpDuplicatesCount.Text = duplicates.ToString();
        TxtIpGroupsCount.Text = _lastFilterResult.IpGroups.Count.ToString();
        TxtIpCashboxesCount.Text = _lastFilterResult.CashboxGroups.Count.ToString();

        SetIpStatus($"Проверка по фильтрам завершена: всего чеков {_lastFilterResult.AllRows.Count}, " +
                    $"с нарушениями {_lastFilterResult.ErrorRows.Count}, " +
                    $"дублей {duplicates}.");
    }

    private void GridIpGroups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_lastFilterResult == null || _suppressIpSelectionSync) return;

        if (GridIpGroups.SelectedItem is not IpGroupSummary group)
        {
            GridIpReceipts.ItemsSource = _lastFilterResult.AllRows;
            return;
        }

        GridIpReceipts.ItemsSource = _lastFilterResult.AllRows
            .Where(r => r.IpName == group.IpName && r.IpInn == group.IpInn)
            .ToList();

        var inn = IpFilterService.NormalizeInn(group.IpInn);
        if (inn.Length == 0) return;

        // Выбор ИП в списке подставляет его ИНН и наименование в профиль проверки,
        // а сохранённый по ИНН профиль восстанавливает галочки НДС/СНО.
        var profile = _ipFilterService.FindProfileByInn(inn);
        TbProfileInn.Text = inn;
        TbProfileName.Text = !string.IsNullOrWhiteSpace(profile?.IpName)
            ? profile!.IpName
            : (group.IpName == "Не указан ИП" ? string.Empty : group.IpName);

        if (profile is not null)
        {
            ChkIsVatPayer.IsChecked = profile.IsVatPayer;
            SetCheckedSnos(profile.AllowedSnos);
            SetCheckedVatRates(profile.AllowedVatRates);
        }
    }

    private void GridCashboxGroups_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_lastFilterResult == null) return;
        if (GridCashboxGroups.SelectedItem is CashboxGroupSummary group)
        {
            GridCashboxReceipts.ItemsSource = _lastFilterResult.AllRows
                .Where(r => r.CashRegisterName == group.CashRegisterName)
                .ToList();
        }
    }


    // ---------- Отображение данных Bravo ----------

    private void RefreshAll()
    {
        List<ImportPackage> packages;
        int receiptsCount;
        decimal totalSum;

        using (var db = _factory.CreateDbContext())
        {
            packages = db.Packages.AsNoTracking()
                .OrderByDescending(p => p.ImportedAt)
                .ThenByDescending(p => p.Id)
                .ToList();

            receiptsCount = db.Receipts.Count();
            // SQLite не агрегирует decimal на стороне БД — суммируем на клиенте.
            totalSum = db.Receipts.AsNoTracking()
                .Select(r => r.TotalSum)
                .ToList()
                .Sum();
        }

        var selectedId = (GridPackages.SelectedItem as ImportPackage)?.Id;

        TxtPackagesCount.Text = packages.Count.ToString();
        TxtChecksCount.Text = receiptsCount.ToString();
        TxtTotalSum.Text = totalSum.ToString("N2", CheckControl.Core.Models.DisplayText.Culture) + " ₽";
        TxtWarningCount.Text = packages.Sum(p => p.WarningRecords).ToString();
        TxtErrorCount.Text = packages.Sum(p => p.ErrorRecords).ToString();
        TxtDuplicateCount.Text = packages.Sum(p => p.DuplicateRecords).ToString();

        _suppressPackageSelection = true;
        try
        {
            GridPackages.ItemsSource = packages;
            if (selectedId is not null)
            {
                GridPackages.SelectedItem = packages.FirstOrDefault(p => p.Id == selectedId);
            }
        }
        finally
        {
            _suppressPackageSelection = false;
        }

        PackagesEmpty.Visibility = packages.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        UpdateGrids();

        if (GridPackages.SelectedItem is null && packages.Count > 0)
        {
            TxtStatus.Text =
                $"Загружено пакетов: {packages.Count}, чеков: {receiptsCount}, сумма: " +
                totalSum.ToString("N2", CheckControl.Core.Models.DisplayText.Culture) +
                " ₽. Выберите пакет, чтобы отфильтровать чеки и журнал.";
        }
    }

    private void UpdateGrids()
    {
        var selected = GridPackages.SelectedItem as ImportPackage;
        List<Receipt> checks;
        List<RowLog> logs;

        using (var db = _factory.CreateDbContext())
        {
            var checksQuery = db.Receipts.AsNoTracking()
                .Include(r => r.ImportPackage)
                .AsQueryable();

            var logsQuery = db.RowLogs.AsNoTracking()
                .Include(l => l.ImportPackage)
                .AsQueryable();

            if (selected is not null)
            {
                checksQuery = checksQuery.Where(r => r.ImportPackageId == selected.Id);
                logsQuery = logsQuery.Where(l => l.ImportPackageId == selected.Id);
            }

            checks = checksQuery
                .OrderByDescending(r => r.SettlementDate)
                .ThenByDescending(r => r.Id)
                .ToList();

            logs = logsQuery
                .OrderByDescending(l => l.Id)
                .Take(2000)
                .ToList();
        }

        GridChecks.ItemsSource = checks;
        GridLogs.ItemsSource = logs;

        ChecksEmpty.Visibility = checks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        LogsEmpty.Visibility = logs.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        BtnDelete.IsEnabled = selected is not null;
        UpdateExportButtonState();
    }

    private void UpdateExportButtonState()
    {
        BtnExportErrors.IsEnabled = !_isImporting && !_isExporting && GridPackages.Items.Count > 0;
    }

    private void GridPackages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressPackageSelection)
        {
            return;
        }

        UpdateGrids();

        if (GridPackages.SelectedItem is ImportPackage package)
        {
            TxtStatus.Text =
                $"Пакет №{package.Id} «{package.FileName}»: строк {package.TotalRecords}, принято {package.ImportedRecords}, " +
                $"с предупреждениями {package.WarningRecords}, ошибок {package.ErrorRecords}, повторов {package.DuplicateRecords}.";
        }
    }

    private void MainTabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        // Событие всплывает и от вложенных TabControl — реагируем только на внешние вкладки.
        if (!ReferenceEquals(e.OriginalSource, MainTabs) || _factory is null)
        {
            return;
        }

        switch (MainTabs.SelectedIndex)
        {
            case 0:
                RefreshAll();
                break;
            case 1:
                _fileCheck?.RefreshAll();
                break;
            case 2:
                _fiscalImport?.RefreshAll();
                break;
            case 3:
                _dataVault?.RefreshAll();
                break;
            case 4:
                ApplyIpFilters();
                break;
        }
    }

    // ---------- Кнопки ----------

    private async void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите файлы выгрузки чеков",
            Multiselect = true,
            Filter = "Файлы выгрузки (*.csv;*.xlsx;*.xml)|*.csv;*.xlsx;*.xml|" +
                     "CSV (*.csv)|*.csv|Excel (*.xlsx)|*.xlsx|XML (*.xml)|*.xml|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        await ImportPathsAsync(dialog.FileNames);
    }

    private async void BtnDemo_Click(object sender, RoutedEventArgs e)
    {
        var samples = Path.Combine(AppContext.BaseDirectory, "Samples");
        if (!Directory.Exists(samples))
        {
            MessageBox.Show("Папка Samples не найдена рядом с программой.", "Демо-данные",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        var files = Directory.GetFiles(samples)
            .Where(f => f.EndsWith(".xlsx", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".xml", StringComparison.OrdinalIgnoreCase)
                        || f.EndsWith(".csv", StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f)
            .ToList();

        if (files.Count == 0)
        {
            MessageBox.Show("В папке Samples нет файлов CSV/XLSX/XML.", "Демо-данные",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        await ImportPathsAsync(files);
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e)
    {
        RefreshAll();
        _fileCheck?.RefreshAll();
        _fiscalImport?.RefreshAll();
        _dataVault?.RefreshAll();
        ApplyIpFilters();
        SetIpStatus($"Данные обновлены: {DateTime.Now:HH:mm:ss}");
    }

    private void BtnDelete_Click(object sender, RoutedEventArgs e)
    {
        if (GridPackages.SelectedItem is not ImportPackage package)
        {
            return;
        }

        var confirmed = MessageBox.Show(
            $"Удалить источник (пакет импорта) №{package.Id} «{package.FileName}»?\n\n" +
            $"Вместе с ним будут удалены чеки этого пакета ({package.ImportedRecords}), их исходные реквизиты, " +
            $"журнал обработки строк и сохранённый снимок исходного файла. Действие необратимо.",
            "Удаление источника",
            MessageBoxButton.YesNo,
            MessageBoxImage.Warning);

        if (confirmed != MessageBoxResult.Yes)
        {
            return;
        }

        try
        {
            using (var db = _factory.CreateDbContext())
            {
                var receiptIds = db.Receipts
                    .Where(r => r.ImportPackageId == package.Id)
                    .Select(r => r.Id);

                db.SourceRequisites.Where(s => receiptIds.Contains(s.ReceiptId)).ExecuteDelete();
                db.Receipts.Where(r => r.ImportPackageId == package.Id).ExecuteDelete();
                db.RowLogs.Where(l => l.ImportPackageId == package.Id).ExecuteDelete();
                db.ImportSourceFiles.Where(s => s.ImportPackageId == package.Id).ExecuteDelete();
                db.Packages.Where(p => p.Id == package.Id).ExecuteDelete();
            }

            RefreshAll();
            TxtStatus.Text =
                $"Источник «{package.FileName}» удалён вместе с чеками ({package.ImportedRecords}), реквизитами, журналом обработки строк и снимком исходного файла.";
        }
        catch (Exception ex)
        {
            MessageBox.Show(
                "Не удалось удалить источник: " + ex.Message,
                "Удаление источника",
                MessageBoxButton.OK,
                MessageBoxImage.Error);
        }
    }

    // ---------- Экспорт только чеков с ошибками ----------

    private ErrorExportOptions BuildExportOptions() => new()
    {
        IncludeWarnings = ChkExportWarnings.IsChecked == true,
        IncludeDuplicates = ChkExportWarnings.IsChecked == true
    };

    private async void BtnExportIpErrors_Click(object sender, RoutedEventArgs e)
    {
        await ExportFilteredIpErrorsAsync(packageId: null);
    }

    private async Task ExportFilteredIpErrorsAsync(int? packageId)
    {
        if (_isExporting) return;

        if (_lastFilterResult is null)
        {
            ApplyIpFilters();
        }

        var errorIds = _lastFilterResult!.ErrorRows
            .Select(r => r.ReceiptId)
            .Distinct()
            .ToList();

        if (errorIds.Count == 0)
        {
            const string msg = "Чеков с ошибками ни при импорте, ни по фильтрам ИП/СНО/НДС не найдено.";
            MessageBox.Show(this, msg, "Экспорт ошибок", MessageBoxButton.OK, MessageBoxImage.Information);
            TxtStatus.Text = msg;
            return;
        }

        var folderDialog = new OpenFolderDialog
        {
            Title = $"Выберите папку для сохранения чеков с ошибками ({errorIds.Count} шт.)",
            Multiselect = false
        };

        if (folderDialog.ShowDialog(this) != true)
        {
            return;
        }

        var directory = folderDialog.FolderName;
        await RunExportAsync(
            () => _exportService.ExportByReceiptIdsAsync(errorIds, directory, packageId),
            "Экспорт чеков с ошибками (с сохранением исходной структуры и ссылок)");
    }

    private async void BtnExportErrors_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting)
        {
            return;
        }

        var options = BuildExportOptions();
        var selected = GridPackages.SelectedItem as ImportPackage;

        // Если технических ошибок импорта нет — автоматически выгружаем нарушения, найденные фильтрами ИП/СНО/НДС
        bool hasImportErrors = selected is not null
            ? HasExportableRows(selected.Id, options)
            : GridPackages.Items.OfType<ImportPackage>().Any(p => HasExportableRows(p.Id, options));

        if (!hasImportErrors)
        {
            await ExportFilteredIpErrorsAsync(selected?.Id);
            return;
        }

        if (selected is null)
        {
            var folderDialog = new OpenFolderDialog
            {
                Title = "Выберите папку для сохранения чеков с ошибками",
                Multiselect = false
            };

            if (folderDialog.ShowDialog(this) != true)
            {
                return;
            }

            var directory = folderDialog.FolderName;
            await RunExportAsync(
                () => _exportService.ExportAllAsync(directory, options),
                "Экспорт чеков с ошибками по всем пакетам");
            return;
        }

        var extension = selected.Format switch
        {
            CheckControl.Core.Models.FileFormat.Xlsx => ".xlsx",
            CheckControl.Core.Models.FileFormat.Xml => ".xml",
            _ => ".csv"
        };
        var filter = selected.Format switch
        {
            CheckControl.Core.Models.FileFormat.Xlsx => "Excel (*.xlsx)|*.xlsx",
            CheckControl.Core.Models.FileFormat.Xml => "XML (*.xml)|*.xml",
            _ => "CSV (*.csv)|*.csv"
        };
        var baseName = Path.GetFileNameWithoutExtension(selected.FileName);
        if (string.IsNullOrWhiteSpace(baseName))
        {
            baseName = "receipts";
        }

        var dialog = new SaveFileDialog
        {
            Title = "Сохранить чеки с ошибками",
            Filter = filter + "|Все файлы (*.*)|*.*",
            DefaultExt = extension.TrimStart('.'),
            AddExtension = true,
            OverwritePrompt = true,
            FileName = baseName + "_ошибки" + extension
        };

        if (dialog.ShowDialog(this) != true)
        {
            return;
        }

        var packageId = selected.Id;
        var outputPath = dialog.FileName;
        await RunExportAsync(
            () => _exportService.ExportPackageAsync(packageId, outputPath, options),
            "Экспорт чеков с ошибками");
    }
    private async Task RunExportAsync(Func<Task<ErrorExportResult>> export, string title)
    {
        _isExporting = true;
        UpdateExportButtonState();
        try
        {
            TxtStatus.Text = title + "…";
            var result = await export();

            if (result.FilesCreated > 0)
            {
                TxtStatus.Text = $"{title}: файлов {result.FilesCreated}, строк {result.TotalExportedRows}. {result.Summary}";
                var files = result.Packages.Where(p => p.HasFile).ToList();
                var text = string.Join(Environment.NewLine, files.Select(p => p.Message)) +
                           Environment.NewLine + Environment.NewLine + "Сохранено:" + Environment.NewLine +
                           string.Join(Environment.NewLine, files.Select(p => p.OutputPath));
                MessageBox.Show(this, text, title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                TxtStatus.Text = result.Summary;
                MessageBox.Show(this, result.Summary, title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"{title}: ошибка — {ex.Message}";
            MessageBox.Show(this, "Не удалось выполнить экспорт: " + ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
        }
        finally
        {
            _isExporting = false;
            UpdateExportButtonState();
        }
    }

    private bool HasExportableRows(int packageId, ErrorExportOptions options)
    {
        using var db = _factory.CreateDbContext();

        if (db.RowLogs.Any(l => l.ImportPackageId == packageId && l.Status == RowStatus.Error))
        {
            return true;
        }

        if (db.Receipts.Any(r => r.ImportPackageId == packageId && r.ValidationStatus == ValidationStatus.Error))
        {
            return true;
        }

        if (!options.IncludeWarnings)
        {
            return false;
        }

        return db.RowLogs.Any(l => l.ImportPackageId == packageId && l.Status == RowStatus.Warning)
               || db.Receipts.Any(r => r.ImportPackageId == packageId && r.ValidationStatus == ValidationStatus.Warning);
    }

    // ---------- Импорт и автоматическая обработка ----------

    private void Bravo_DragOver(object sender, DragEventArgs e)
    {
        e.Effects = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    private async void Bravo_Drop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is string[] files && files.Length > 0)
        {
            e.Handled = true;
            await ImportPathsAsync(files);
        }
    }

    private async Task ImportPathsAsync(IEnumerable<string> paths)
    {
        if (_isImporting)
        {
            return;
        }

        var files = paths.Where(p => !string.IsNullOrWhiteSpace(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (files.Count == 0)
        {
            return;
        }

        _isImporting = true;
        BtnImport.IsEnabled = false;
        UpdateExportButtonState();
        try
        {
            var results = new List<ImportResult>();
            var importedPaths = new List<string>();
            var messages = new List<string>();

            foreach (var path in files)
            {
                TxtStatus.Text = $"Импорт «{Path.GetFileName(path)}»…";
                try
                {
                    var result = await Task.Run(() => _importService.ImportFile(path));
                    results.Add(result);
                    if (result.Success && !result.IsDuplicate && result.ImportedRecords > 0)
                    {
                        importedPaths.Add(path);
                    }

                    messages.Add($"{result.FileName}: {result.Message}");
                }
                catch (Exception ex)
                {
                    var name = Path.GetFileName(path);
                    messages.Add($"{name}: ошибка — {ex.Message}");
                    results.Add(ImportResult.Failed(name, "Ошибка импорта: " + ex.Message));
                }
            }

            RefreshAll();

            var lastPackageId = results.LastOrDefault(r => r.PackageId > 0)?.PackageId;
            if (lastPackageId is > 0)
            {
                var package = GridPackages.Items.OfType<ImportPackage>().FirstOrDefault(p => p.Id == lastPackageId);
                if (package is not null)
                {
                    GridPackages.SelectedItem = package;
                }
            }

            var imported = results.Sum(r => r.ImportedRecords);
            var duplicateFiles = results.Count(r => r.IsDuplicate);
            var duplicates = results.Sum(r => r.DuplicateRecords);
            var failed = results.Count(r => !r.Success && !r.IsDuplicate);

            var importSummary =
                $"Импорт: файлов {files.Count}, добавлено чеков {imported}" +
                (duplicates > 0 ? $", повторов {duplicates}" : string.Empty) +
                (duplicateFiles > 0 ? $" (повторных файлов {duplicateFiles})" : string.Empty) +
                (failed > 0 ? $", ошибок {failed}" : string.Empty);

            if (importedPaths.Count == 0)
            {
                TxtStatus.Text = importSummary + " · " + string.Join(" | ", messages);
                return;
            }

            TxtStatus.Text = importSummary + " · автоматическая обработка…";

            // Остальные вкладки наполняются автоматически по тем же файлам.
            var moduleSummary = new List<string>();

            if (_fileCheck is not null)
            {
                try
                {
                    var checkResults = await _fileCheck.CheckFilesSilentlyAsync(importedPaths);
                    if (checkResults.Count > 0)
                    {
                        var passed = checkResults.Count(r => r.Completed && r.Status == RunStatus.Passed);
                        var warned = checkResults.Count(r => r.Completed && r.Status == RunStatus.PassedWithWarnings);
                        var failedRuns = checkResults.Count(r => !r.Completed || r.Status == RunStatus.Failed);
                        moduleSummary.Add(
                            $"FileCheck: {checkResults.Count} проверено, {passed} пройдено, {warned} с замечаниями, {failedRuns} не пройдено");
                    }
                }
                catch (Exception ex)
                {
                    moduleSummary.Add("FileCheck: ошибка — " + ex.Message);
                }
            }

            if (_fiscalImport is not null)
            {
                try
                {
                    var fiscalResults = await _fiscalImport.ImportFilesSilentlyAsync(importedPaths);
                    if (fiscalResults.Count > 0)
                    {
                        moduleSummary.Add(
                            $"FiscalImport: пакетов {fiscalResults.Count(r => r.Success)}, чеков {fiscalResults.Sum(r => r.ImportedRecords)}");

                    }
                }
                catch (Exception ex)
                {
                    moduleSummary.Add("FiscalImport: ошибка — " + ex.Message);
                }
            }

            if (_dataVault is not null)
            {
                try
                {
                    var vaultResults = await _dataVault.ImportFilesSilentlyAsync(importedPaths);
                    if (vaultResults.Count > 0)
                    {
                        moduleSummary.Add(
                            $"DataVault: сохранено {vaultResults.Sum(r => r.AcceptedRecords)}, отклонено {vaultResults.Sum(r => r.RejectedRecords)}");
                    }
                }
                catch (Exception ex)
                {
                    moduleSummary.Add("DataVault: ошибка — " + ex.Message);
                }
            }

            TxtStatus.Text = moduleSummary.Count > 0
                ? importSummary + " · " + string.Join(" · ", moduleSummary)
                : importSummary;
        }
        finally
        {
            _isImporting = false;
            BtnImport.IsEnabled = true;
            UpdateExportButtonState();
        }
    }
}
