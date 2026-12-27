using System.IO;
using System.Windows;
using System.Windows.Controls;
using CheckControl.Core.Data;
using CheckControl.Core.Export;
using CheckControl.Core.Import;
using CheckControl.Core.Models;
using Microsoft.EntityFrameworkCore;
using Microsoft.Win32;

namespace CheckControl.App;

public partial class MainWindow : Window
{
    private readonly CheckControlDbContextFactory _factory;
    private readonly ImportService _importService;
    private readonly ErrorReceiptExportService _exportService;
    private bool _isExporting;

    public MainWindow()
    {
        InitializeComponent();

        var dbPath = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "CheckControl",
            "checkcontrol.db");
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);

        var options = new DbContextOptionsBuilder<CheckControlDbContext>()
            .UseSqlite($"Data Source={dbPath}")
            .Options;

        _factory = new CheckControlDbContextFactory(options);
        _importService = new ImportService(_factory);
        _exportService = new ErrorReceiptExportService(_factory);

        using (var db = _factory.CreateDbContext())
        {
            DbInitializer.EnsureSchema(db);
        }

        TxtDbPath.Text = "БД: " + dbPath;
        RefreshAll();
    }

    private void RefreshAll()
    {
        using var db = _factory.CreateDbContext();

        var packages = db.Packages.AsNoTracking()
            .OrderByDescending(p => p.ImportedAt)
            .ToList();

        var checks = db.Receipts.AsNoTracking()
            .Include(r => r.ImportPackage)
            .OrderByDescending(r => r.SettlementDate)
            .ToList();

        var logs = db.RowLogs.AsNoTracking()
            .Include(l => l.ImportPackage)
            .OrderByDescending(l => l.Id)
            .Take(1000)
            .ToList();

        var selectedId = (GridPackages.SelectedItem as ImportPackage)?.Id;

        GridPackages.ItemsSource = packages;
        GridChecks.ItemsSource = checks;
        GridLogs.ItemsSource = logs;
        UpdateExportButtonState();

        if (selectedId is not null)
        {
            GridPackages.SelectedItem = packages.FirstOrDefault(p => p.Id == selectedId);
        }
    }

    private void UpdateExportButtonState()
    {
        BtnExportErrors.IsEnabled = !_isExporting && GridPackages.Items.Count > 0;
    }

    private void BtnImport_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog
        {
            Title = "Выберите файл с чеками",
            Filter = "Все поддерживаемые (*.xlsx;*.xml;*.csv)|*.xlsx;*.xml;*.csv|" +
                     "Excel (*.xlsx)|*.xlsx|XML (*.xml)|*.xml|CSV (*.csv)|*.csv|Все файлы (*.*)|*.*"
        };

        if (dialog.ShowDialog() != true)
        {
            return;
        }

        ImportPath(dialog.FileName);
    }

    private void ImportPath(string path)
    {
        try
        {
            var result = _importService.ImportFile(path);

            if (result.IsDuplicate)
            {
                MessageBox.Show(result.Message, "Повторный импорт", MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else if (!result.Success && result.Errors.Count == 0)
            {
                MessageBox.Show(result.Message, "Импорт", MessageBoxButton.OK, MessageBoxImage.Warning);
            }

            TxtStatus.Text = $"{result.FileName}: {result.Message}";
            RefreshAll();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Ошибка импорта: " + ex.Message, "CheckControl", MessageBoxButton.OK, MessageBoxImage.Error);
            TxtStatus.Text = "Ошибка импорта: " + ex.Message;
        }
    }

    private void BtnDemo_Click(object sender, RoutedEventArgs e)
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
            .ToList();

        if (files.Count == 0)
        {
            MessageBox.Show("В папке Samples нет файлов XLSX/XML/CSV.", "Демо-данные",
                MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }

        foreach (var file in files)
        {
            ImportPath(file);
        }
    }

    private void BtnRefresh_Click(object sender, RoutedEventArgs e) => RefreshAll();

    // ---------- Экспорт только чеков с ошибками ----------

    private ErrorExportOptions BuildExportOptions() => new()
    {
        IncludeWarnings = ChkExportWarnings.IsChecked == true,
        IncludeDuplicates = ChkExportWarnings.IsChecked == true
    };

    private async void BtnExportErrors_Click(object sender, RoutedEventArgs e)
    {
        if (_isExporting)
        {
            return;
        }

        var options = BuildExportOptions();
        var selected = GridPackages.SelectedItem as ImportPackage;

        if (selected is not null && !HasExportableRows(selected.Id, options))
        {
            var hint = options.IncludeWarnings
                ? "В пакете нет ни чеков с ошибками, ни предупреждений, ни дубликатов."
                : "В пакете нет чеков с ошибками. Если нужны также предупреждения и дубликаты — отметьте флажок «включая предупреждения и дубликаты».";
            MessageBox.Show(hint, "Экспорт ошибок", MessageBoxButton.OK, MessageBoxImage.Information);
            TxtStatus.Text = hint;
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
            FileFormat.Xlsx => ".xlsx",
            FileFormat.Xml => ".xml",
            _ => ".csv"
        };
        var filter = selected.Format switch
        {
            FileFormat.Xlsx => "Excel (*.xlsx)|*.xlsx",
            FileFormat.Xml => "XML (*.xml)|*.xml",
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
                MessageBox.Show(text, title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
            else
            {
                TxtStatus.Text = result.Summary;
                MessageBox.Show(result.Summary, title, MessageBoxButton.OK, MessageBoxImage.Information);
            }
        }
        catch (Exception ex)
        {
            TxtStatus.Text = $"{title}: ошибка — {ex.Message}";
            MessageBox.Show("Не удалось выполнить экспорт: " + ex.Message, title, MessageBoxButton.OK, MessageBoxImage.Error);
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

    private void GridPackages_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (GridPackages.SelectedItem is not ImportPackage package)
        {
            return;
        }

        using var db = _factory.CreateDbContext();
        GridChecks.ItemsSource = db.Receipts.AsNoTracking()
            .Include(r => r.ImportPackage)
            .Where(r => r.ImportPackageId == package.Id)
            .OrderByDescending(r => r.SettlementDate)
            .ToList();

        TxtStatus.Text =
            $"Пакет «{package.FileName}»: строк {package.TotalRecords}, успешно {package.SuccessRecords}, " +
            $"с замечаниями {package.WarningRecords}, ошибок {package.ErrorRecords}, повторов {package.DuplicateRecords}.";
    }
}
