namespace CheckControl.Core.Models;

/// <summary>
/// Полный снимок исходного файла пакета импорта (байты «как есть»).
/// Нужен для экспорта чеков с ошибками: из исходного документа можно
/// восстановить все поля, стили, объединения ячеек, колонтитулы и прочее
/// оформление, даже если сам файл на диске уже изменён или удалён.
/// Хранится в отдельной таблице, чтобы не загружать содержимое при
/// отображении списка пакетов.
/// </summary>
public class ImportSourceFile
{
    /// <summary>Пакет импорта (первичный ключ и внешний ключ одновременно).</summary>
    public int ImportPackageId { get; set; }

    public ImportPackage? ImportPackage { get; set; }

    /// <summary>Имя исходного файла (без пути).</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Формат файла: CSV, XML или XLSX.</summary>
    public FileFormat Format { get; set; }

    /// <summary>SHA-256 содержимого файла.</summary>
    public string FileHash { get; set; } = string.Empty;

    /// <summary>Размер содержимого в байтах.</summary>
    public long SizeBytes { get; set; }

    /// <summary>Исходные байты файла.</summary>
    public byte[] Content { get; set; } = Array.Empty<byte>();
}
