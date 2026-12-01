namespace EliteSIP.App.Incoming;

/// <summary>Вид номера звонящего после приведения к национальному формату.</summary>
public enum NumberCategory
{
    /// <summary>Добавочный: 2–5 цифр.</summary>
    Internal,

    /// <summary>Мобильный РФ: 10 цифр, первая 9.</summary>
    Mobile,

    /// <summary>Городской РФ: 10 цифр, первая 3, 4 или 8 (кроме 80x).</summary>
    Landline,

    /// <summary>8-800 и прочие негеографические 80x.</summary>
    TollFree,

    /// <summary>Не российский номер.</summary>
    International,

    /// <summary>Номер скрыт или его нет.</summary>
    Hidden,

    /// <summary>Всё остальное: короткие сервисные и прочие.</summary>
    Other,
}

/// <summary>Чем правило сопоставляется с номером.</summary>
public enum CallRuleMatch
{
    Category,
    Number,
    Prefix,
}

/// <summary>Что фильтр делает с подошедшим вызовом.</summary>
public enum CallFilterAction
{
    /// <summary>486 Busy: звонящий слышит «занято».</summary>
    Reject,

    /// <summary>480: не показывать, очередь сразу идёт к следующему оператору.</summary>
    Skip,

    /// <summary>Карточка без рингтона.</summary>
    Silent,
}

/// <summary>Условие правила: вид сопоставления и значение.</summary>
public sealed record CallCondition(CallRuleMatch Match, string Value);

/// <summary>Правило фильтра. <see cref="ExpiresAt"/> — необязательный срок.</summary>
public sealed record CallFilterRule(CallCondition Condition, CallFilterAction Action, DateTimeOffset? ExpiresAt = null);

/// <summary>Правило автоперевода: подошедший вызов принимается и переводится на <see cref="Target"/>.</summary>
public sealed record AutoTransferRule(CallCondition Condition, string Target);

/// <summary>
/// Приведение номеров и разбор правил.
/// </summary>
///
/// <remarks>
/// Номера РФ приходят от АТС по-разному: <c>9181234567</c>, <c>89181234567</c>,
/// <c>+79181234567</c>. Сравнение идёт по национальному виду — десяти цифрам
/// без 7/8, — поэтому все три записи одного номера равны и в правилах, и в
/// звонке.
/// </remarks>
public static class CallRules
{
    private static readonly string[] HiddenMarkers = ["anonymous", "unknown", "restricted", "unavailable", "private"];

    /// <summary>Цифры номера в национальном виде: у 11 цифр с 7/8 первая отбрасывается.</summary>
    public static string National(string? raw)
    {
        var digits = Digits(raw);
        return digits.Length == 11 && digits[0] is '7' or '8' ? digits[1..] : digits;
    }

    public static NumberCategory Categorize(string? raw)
    {
        var text = (raw ?? string.Empty).Trim();
        var digits = Digits(text);
        if (digits.Length == 0
            || HiddenMarkers.Any(marker => text.Contains(marker, StringComparison.OrdinalIgnoreCase)))
        {
            return NumberCategory.Hidden;
        }

        if (text.StartsWith('+') && !text.StartsWith("+7", StringComparison.Ordinal)
            || digits.StartsWith("00", StringComparison.Ordinal)
            || digits.StartsWith("810", StringComparison.Ordinal) && digits.Length > 11
            || digits.Length > 11
            || digits.Length == 11 && digits[0] is not ('7' or '8'))
        {
            return NumberCategory.International;
        }

        var national = National(digits);
        if (national.Length is >= 2 and <= 5)
        {
            return NumberCategory.Internal;
        }

        if (national.Length != 10)
        {
            return NumberCategory.Other;
        }

        return national[0] switch
        {
            '9' => NumberCategory.Mobile,
            '8' when national[1] == '0' => NumberCategory.TollFree,
            '3' or '4' or '8' => NumberCategory.Landline,

            // +7 7xx — Казахстан.
            '7' => NumberCategory.International,
            _ => NumberCategory.Other,
        };
    }

    public static bool Matches(CallCondition condition, string? caller)
    {
        ArgumentNullException.ThrowIfNull(condition);
        switch (condition.Match)
        {
            case CallRuleMatch.Category:
                return Enum.TryParse<NumberCategory>(condition.Value, ignoreCase: true, out var category)
                    && Categorize(caller) == category;

            case CallRuleMatch.Number:
                var listed = National(condition.Value);
                return listed.Length > 0 && listed == National(caller);

            case CallRuleMatch.Prefix:
                // Префикс — в национальном виде (862, 918123). «+7» в начале
                // снимается, остальные цифры остаются как есть: «8812» и «812»
                // без знака не отличить, и угадывать здесь нельзя.
                var value = condition.Value.Trim();
                var prefix = value.StartsWith("+7", StringComparison.Ordinal) ? Digits(value[2..]) : Digits(value);
                return prefix.Length > 0 && Categorize(caller) is not NumberCategory.Hidden
                    && National(caller).StartsWith(prefix, StringComparison.Ordinal);

            default:
                return false;
        }
    }

    /// <summary>Первое действующее подходящее правило или <c>null</c>.</summary>
    public static CallFilterRule? Filter(IEnumerable<CallFilterRule> rules, string? caller, DateTimeOffset now)
        => rules.FirstOrDefault(rule => (rule.ExpiresAt is not { } until || until > now) && Matches(rule.Condition, caller));

    /// <summary>Куда перевести вызов или <c>null</c>.</summary>
    public static string? TransferTarget(IEnumerable<AutoTransferRule> rules, string? caller)
        => rules.FirstOrDefault(rule => rule.Target.Trim().Length > 0 && Matches(rule.Condition, caller))?.Target.Trim();

    private static string Digits(string? value) => new((value ?? string.Empty).Where(char.IsAsciiDigit).ToArray());
}
