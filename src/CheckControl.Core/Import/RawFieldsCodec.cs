using System.Text.Json;

namespace CheckControl.Core.Import;

/// <summary>
/// Сериализация исходных полей строки (<see cref="RawField"/>) в JSON для хранения
/// в <c>RowLogs.RawFieldsJson</c>. Формат: <c>[{"Name":"...","Value":"..."}]</c>.
/// Значения сохраняются полностью, без усечения.
/// </summary>
public static class RawFieldsCodec
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = false
    };

    private sealed class FieldDto
    {
        public string Name { get; set; } = string.Empty;

        public string Value { get; set; } = string.Empty;
    }

    /// <summary>Сериализует поля строки в JSON.</summary>
    public static string Serialize(IEnumerable<RawField> fields)
    {
        var list = fields.Select(f => new FieldDto { Name = f.Name, Value = f.Value }).ToList();
        return JsonSerializer.Serialize(list, SerializerOptions);
    }

    /// <summary>Восстанавливает поля строки из JSON. При ошибке разбора возвращает пустой список.</summary>
    public static List<RawField> Deserialize(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new List<RawField>();
        }

        try
        {
            var list = JsonSerializer.Deserialize<List<FieldDto>>(json, SerializerOptions);
            if (list is null)
            {
                return new List<RawField>();
            }

            return list
                .Where(f => f is not null)
                .Select(f => new RawField(f.Name ?? string.Empty, f.Value ?? string.Empty))
                .ToList();
        }
        catch (JsonException)
        {
            return new List<RawField>();
        }
    }
}
