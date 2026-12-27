using System;
using System.Collections.Generic;
using System.Globalization;

namespace CheckControl.Core.Import;

public static class CsvHeaderResolver
{
    private static readonly string[] DefaultOfd41Headers =
    {
        "Дата/время",                                    // 0
        "Магазин",                                       // 1
        "Имя кассы",                                     // 2
        "Доп. комментарий по кассе",                     // 3
        "Адрес расчетов (тег 1009)",                     // 4
        "РНМ",                                           // 5
        "Номер ФН",                                      // 6
        "ФП",                                            // 7
        "Номер документа",                               // 8
        "Тип ФД",                                        // 9
        "Номер смены",                                   // 10
        "Кассир",                                        // 11
        "ИНН кассира",                                   // 12
        "Номер чека за смену",                           // 13
        "Без НДС",                                       // 14
        "НДС 0%",                                        // 15
        "НДС 10%",                                       // 16
        "НДС 20%",                                       // 17
        "НДС 10/110",                                    // 18
        "НДС 20/120",                                    // 19
        "НДС 5%",                                        // 20
        "НДС 7%",                                        // 21
        "НДС 5/105",                                     // 22
        "НДС 7/107",                                     // 23
        "НДС 22%",                                       // 24
        "НДС 22/122",                                    // 25
        "Признак расчета",                               // 26
        "Наличными",                                     // 27
        "Электронными",                                  // 28
        "Предоплата (аванс)",                            // 29
        "Зачет предоплаты (аванса)",                     // 30
        "Постоплата(кредитами)",                         // 31
        "Встречными представлениями",                    // 32
        "Итого",                                         // 33
        "Тип налогообложения",                           // 34
        "ИНН покупателя",                                // 35
        "Покупатель",                                    // 36
        "Способ расчёта",                                // 37
        "Доп. идентификатор предмета расчета (тег 1191)",// 38
        "Посмотреть чек",                                // 39
        "Статус чека в ФНС"                              // 40
    };

    private static readonly string[] DateFormats =
    {
        "dd.MM.yyyy HH:mm:ss", "dd.MM.yyyy HH:mm", "dd.MM.yyyy",
        "yyyy-MM-dd HH:mm:ss", "yyyy-MM-dd HH:mm", "yyyy-MM-dd"
    };

    public static (List<string> Headers, int DataStartIndex) Resolve(IReadOnlyList<string> firstRow)
    {
        if (firstRow.Count == 0)
            return (new List<string>(), 1);

        string firstCell = firstRow[0].Trim().Trim('"');

        bool firstRowIsData =
            DateTime.TryParseExact(firstCell, DateFormats, CultureInfo.InvariantCulture, DateTimeStyles.None, out _) ||
            DateTime.TryParse(firstCell, new CultureInfo("ru-RU"), DateTimeStyles.None, out _);

        if (!firstRowIsData)
        {
            return (new List<string>(firstRow), 1);
        }

        var headers = new List<string>(firstRow.Count);
        for (int i = 0; i < firstRow.Count; i++)
        {
            headers.Add(i < DefaultOfd41Headers.Length ? DefaultOfd41Headers[i] : $"Колонка_{i + 1}");
        }

        return (headers, 0);
    }
}
