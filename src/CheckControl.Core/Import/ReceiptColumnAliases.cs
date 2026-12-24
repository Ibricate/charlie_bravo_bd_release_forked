using System;
using System.Collections.Generic;
using System.Linq;

namespace charlie_bravo_bd.Import;

public enum ReceiptFieldKey
{
    // Обязательные и фискальные поля
    IssuedAt,
    FiscalDocNumber,
    FnNumber,
    KktRegNumber,
    Fpd,
    OperationType,
    TaxSystem,
    TotalAmount,

    // Контекст магазина, кассы, смены и кассира (необязательные)
    SellerName,
    CashboxName,
    CashboxComment,
    SettlementAddress,
    FiscalDocType,
    ShiftNumber,
    CashierName,
    CashierInn,
    ReceiptNumberInShift,
    CustomerInn,
    CustomerName,
    CalculationMethod,
    SubjectIdTag1191,
    FnsStatus,

    // 6 видов оплаты (PaymentTypeId: 1..6)
    PayCash,
    PayCashless,
    PayPrepayment,
    PayAdvanceOffset,
    PayPostpayment,
    PayOther,

    // 12 ставок НДС (VatRateId: 1..12)
    VatNoVat,
    Vat0,
    Vat5,
    Vat7,
    Vat10,
    Vat20,
    Vat22,
    Vat5_105,
    Vat7_107,
    Vat10_110,
    Vat20_120,
    Vat22_122
}

public static class ReceiptColumnAliases
{
    /// <summary>
    /// Словарь синонимов заголовков Excel/CSV для подстраховки при изменении схемы файла.
    /// </summary>
    public static readonly IReadOnlyDictionary<ReceiptFieldKey, string[]> Aliases =
        new Dictionary<ReceiptFieldKey, string[]>
        {
            // --- Основные реквизиты ---
            [ReceiptFieldKey.IssuedAt] = new[]
            {
                "Дата/время", "Дата и время", "Дата чека", "Дата", "Дата расчёта", "Дата расчета", "Время"
            },
            [ReceiptFieldKey.FiscalDocNumber] = new[]
            {
                "Номер документа", "Номер ФД", "№ ФД", "ФД", "Номер фискального документа"
            },
            [ReceiptFieldKey.FnNumber] = new[]
            {
                "Номер ФН", "ФН", "№ ФН", "Заводской номер ФН"
            },
            [ReceiptFieldKey.KktRegNumber] = new[]
            {
                "РНМ", "РН ККТ", "Регистрационный номер ККТ", "Рег. номер ККТ", "ККТ"
            },
            [ReceiptFieldKey.Fpd] = new[]
            {
                "ФП", "ФПД", "Фискальный признак", "Фискальный признак документа"
            },
            [ReceiptFieldKey.OperationType] = new[]
            {
                "Признак расчета", "Признак расчёта", "Тип операции", "Вид операции", "Операция"
            },
            [ReceiptFieldKey.TaxSystem] = new[]
            {
                "Тип налогообложения", "СНО", "Система налогообложения", "Применяемая СНО", "Налогообложение"
            },
            [ReceiptFieldKey.TotalAmount] = new[]
            {
                "Итого", "Итоговая сумма", "Сумма чека", "Сумма", "Всего", "Итог"
            },

            // --- Контекст точки и смены ---
            [ReceiptFieldKey.SellerName] = new[]
            {
                "Магазин", "Продавец", "Организация", "Наименование продавца", "Торговая точка"
            },
            [ReceiptFieldKey.CashboxName] = new[]
            {
                "Имя кассы", "Касса", "Наименование кассы", "Название кассы"
            },
            [ReceiptFieldKey.CashboxComment] = new[]
            {
                "Доп. комментарий по кассе", "Комментарий по кассе", "Комментарий"
            },
            [ReceiptFieldKey.SettlementAddress] = new[]
            {
                "Адрес расчетов (тег 1009)", "Адрес расчётов", "Адрес расчетов", "Адрес", "Место расчетов"
            },
            [ReceiptFieldKey.FiscalDocType] = new[]
            {
                "Тип ФД", "Тип документа", "Вид документа"
            },
            [ReceiptFieldKey.ShiftNumber] = new[]
            {
                "Номер смены", "Смена", "№ смены"
            },
            [ReceiptFieldKey.CashierName] = new[]
            {
                "Кассир", "ФИО кассира", "Оператор"
            },
            [ReceiptFieldKey.CashierInn] = new[]
            {
                "ИНН кассира"
            },
            [ReceiptFieldKey.ReceiptNumberInShift] = new[]
            {
                "Номер чека за смену", "Чек за смену", "№ чека за смену", "Номер чека"
            },
            [ReceiptFieldKey.CustomerInn] = new[]
            {
                "ИНН покупателя", "ИНН клиента"
            },
            [ReceiptFieldKey.CustomerName] = new[]
            {
                "Покупатель", "Клиент", "Контрагент"
            },
            [ReceiptFieldKey.CalculationMethod] = new[]
            {
                "Способ расчёта", "Способ расчета", "Признак способа расчета"
            },
            [ReceiptFieldKey.SubjectIdTag1191] = new[]
            {
                "Доп. идентификатор предмета расчета (тег 1191)", "Тег 1191", "Доп. реквизит предмета расчета"
            },
            [ReceiptFieldKey.FnsStatus] = new[]
            {
                "Статус чека в ФНС", "Статус ФНС", "Статус"
            },

            // --- Виды оплаты (Id 1..6) ---
            [ReceiptFieldKey.PayCash] = new[]
            {
                "Наличными", "Наличные", "Оплата наличными", "Нал"
            },
            [ReceiptFieldKey.PayCashless] = new[]
            {
                "Электронными", "Безналичными", "Безналичные", "Картой", "Банковской картой", "Безнал"
            },
            [ReceiptFieldKey.PayPrepayment] = new[]
            {
                "Предоплата (аванс)", "Предоплата", "Аванс"
            },
            [ReceiptFieldKey.PayAdvanceOffset] = new[]
            {
                "Зачет предоплаты (аванса)", "Зачёт предоплаты (аванса)", "Зачет аванса", "Зачет предоплаты"
            },
            [ReceiptFieldKey.PayPostpayment] = new[]
            {
                "Постоплата(кредитами)", "Постоплата (кредитами)", "Постоплата", "Кредит", "В кредит"
            },
            [ReceiptFieldKey.PayOther] = new[]
            {
                "Встречными представлениями", "Встречное предоставление", "Иная форма оплаты", "Иное"
            },

            // --- Ставки НДС (Id 1..12) ---
            [ReceiptFieldKey.VatNoVat] = new[] { "Без НДС", "НДС не облагается" },
            [ReceiptFieldKey.Vat0] = new[] { "НДС 0%", "Ставка НДС 0%", "0%" },
            [ReceiptFieldKey.Vat5] = new[] { "НДС 5%", "Ставка НДС 5%", "5%" },
            [ReceiptFieldKey.Vat7] = new[] { "НДС 7%", "Ставка НДС 7%", "7%" },
            [ReceiptFieldKey.Vat10] = new[] { "НДС 10%", "Ставка НДС 10%", "10%" },
            [ReceiptFieldKey.Vat20] = new[] { "НДС 20%", "Ставка НДС 20%", "20%" },
            [ReceiptFieldKey.Vat22] = new[] { "НДС 22%", "Ставка НДС 22%", "22%" },
            [ReceiptFieldKey.Vat5_105] = new[] { "НДС 5/105", "5/105" },
            [ReceiptFieldKey.Vat7_107] = new[] { "НДС 7/107", "7/107" },
            [ReceiptFieldKey.Vat10_110] = new[] { "НДС 10/110", "10/110" },
            [ReceiptFieldKey.Vat20_120] = new[] { "НДС 20/120", "20/120" },
            [ReceiptFieldKey.Vat22_122] = new[] { "НДС 22/122", "22/122" }
        };

    /// <summary>
    /// Привязка полей оплат к PaymentTypeId из таблицы dbo.PaymentTypes.
    /// </summary>
    public static readonly IReadOnlyDictionary<ReceiptFieldKey, int> PaymentTypeMap =
        new Dictionary<ReceiptFieldKey, int>
        {
            [ReceiptFieldKey.PayCash] = 1,
            [ReceiptFieldKey.PayCashless] = 2,
            [ReceiptFieldKey.PayPrepayment] = 3,
            [ReceiptFieldKey.PayAdvanceOffset] = 4,
            [ReceiptFieldKey.PayPostpayment] = 5,
            [ReceiptFieldKey.PayOther] = 6
        };

    /// <summary>
    /// Привязка полей НДС к VatRateId из таблицы dbo.VatRates.
    /// </summary>
    public static readonly IReadOnlyDictionary<ReceiptFieldKey, int> VatRateMap =
        new Dictionary<ReceiptFieldKey, int>
        {
            [ReceiptFieldKey.VatNoVat] = 1,
            [ReceiptFieldKey.Vat0] = 2,
            [ReceiptFieldKey.Vat5] = 3,
            [ReceiptFieldKey.Vat7] = 4,
            [ReceiptFieldKey.Vat10] = 5,
            [ReceiptFieldKey.Vat20] = 6,
            [ReceiptFieldKey.Vat22] = 7,
            [ReceiptFieldKey.Vat5_105] = 8,
            [ReceiptFieldKey.Vat7_107] = 9,
            [ReceiptFieldKey.Vat10_110] = 10,
            [ReceiptFieldKey.Vat20_120] = 11,
            [ReceiptFieldKey.Vat22_122] = 12
        };

    /// <summary>
    /// Определяет индексы колонок по строке заголовков файла (без учёта регистра, пробелов и ё/е).
    /// </summary>
    public static Dictionary<ReceiptFieldKey, int> MapHeaders(IReadOnlyList<string> headers)
    {
        var normalizedHeaders = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < headers.Count; i++)
        {
            var norm = Normalize(headers[i]);
            if (!string.IsNullOrEmpty(norm) && !normalizedHeaders.ContainsKey(norm))
                normalizedHeaders[norm] = i;
        }

        var result = new Dictionary<ReceiptFieldKey, int>();
        foreach (var (key, variants) in Aliases)
        {
            foreach (var variant in variants)
            {
                if (normalizedHeaders.TryGetValue(Normalize(variant), out int colIndex))
                {
                    result[key] = colIndex;
                    break;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Проверяет, что в файле присутствуют минимально необходимые для БД колонки.
    /// </summary>
    public static List<ReceiptFieldKey> GetMissingRequiredColumns(IReadOnlyDictionary<ReceiptFieldKey, int> mapped)
    {
        var required = new[]
        {
            ReceiptFieldKey.IssuedAt,
            ReceiptFieldKey.TotalAmount
        };

        return required.Where(k => !mapped.ContainsKey(k)).ToList();
    }

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return string.Empty;

        return string.Join(" ", value.Trim().ToLowerInvariant().Replace('ё', 'е')
            .Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries));
    }
}