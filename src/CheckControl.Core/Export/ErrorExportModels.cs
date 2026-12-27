using CheckControl.Core.Models;

namespace CheckControl.Core.Export;

/// <summary>Настройки экспорта чеков с ошибками.</summary>
public sealed class ErrorExportOptions
{
    /// <summary>
    /// Дополнительно включать чеки с предупреждениями
    /// (<see cref="ValidationStatus.Warning"/> — принятые чеки с замечаниями).
    /// По умолчанию выгружаются только ошибки.
    /// </summary>
    public bool IncludeWarnings { get; set; }

    /// <summary>
    /// Дополнительно включать строки-дубликаты (повторные чеки, отклонённые
    /// при импорте и не попавшие в таблицу <c>Receipts</c>).
    /// По умолчанию выгружаются только ошибки.
    /// </summary>
    public bool IncludeDuplicates { get; set; }
}

/// <summary>Итог экспорта по одному пакету импорта.</summary>
public sealed class ErrorExportPackageResult
{
    public int PackageId { get; init; }

    public string PackageName { get; init; } = string.Empty;

    public FileFormat Format { get; init; }

    /// <summary>Путь к созданному файлу (null, если выгружать было нечего).</summary>
    public string? OutputPath { get; set; }

    /// <summary>Сколько строк (чеков) реально попало в выгруженный документ.</summary>
    public int ExportedRows { get; set; }

    /// <summary>Строк со статусом «Ошибка» в пакете.</summary>
    public int ErrorRows { get; set; }

    /// <summary>Чеков с предупреждениями (замечаниями) в пакете.</summary>
    public int WarningRows { get; set; }

    /// <summary>Строк-дубликатов (повторных чеков) в пакете.</summary>
    public int DuplicateRows { get; set; }

    /// <summary>Файл не разобран при импорте — выгружена исходная копия целиком.</summary>
    public bool IsOriginalCopy { get; set; }

    /// <summary>Исходный снимок файла отсутствовал, документ сформирован заново по полям строк.</summary>
    public bool UsedFallback { get; set; }

    public string Message { get; set; } = string.Empty;

    public bool HasFile => !string.IsNullOrEmpty(OutputPath);

    public string FormatText => DisplayText.Format(Format);

    public string OutputName => string.IsNullOrEmpty(OutputPath) ? "—" : Path.GetFileName(OutputPath);
}

/// <summary>Итог экспорта чеков с ошибками (одного пакета или всех пакетов).</summary>
public sealed class ErrorExportResult
{
    public List<ErrorExportPackageResult> Packages { get; } = new();

    public int TotalExportedRows => Packages.Sum(p => p.ExportedRows);

    public int FilesCreated => Packages.Count(p => p.HasFile);

    public bool Success => FilesCreated > 0;

    public string Summary
    {
        get
        {
            if (Packages.Count == 0)
            {
                return "Пакетов с чеками с ошибками не найдено.";
            }

            if (FilesCreated == 0)
            {
                return Packages[0].Message;
            }

            var parts = Packages
                .Where(p => p.HasFile)
                .Select(p => p.IsOriginalCopy
                    ? $"«{p.PackageName}»: исходный файл (не разобран)"
                    : $"«{p.PackageName}»: строк {p.ExportedRows} → {p.OutputName}");
            return string.Join("; ", parts);
        }
    }
}
