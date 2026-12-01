using System.Collections.ObjectModel;
using System.Text.Json.Serialization;
using EliteSIP.App.Incoming;
using EliteSIP.App.Panel;

namespace EliteSIP.App.Settings;

/// <summary>Строка правила фильтра или автоперевода в том виде, в каком её правят.</summary>
///
/// <remarks>
/// Один тип на оба списка: у фильтра значимо <see cref="Action"/>, у
/// автоперевода — <see cref="Target"/>. Разбирает их <see cref="CallRules"/>.
/// </remarks>
public sealed class CallRuleSetting : Observable
{
    private CallRuleMatch _match = CallRuleMatch.Number;
    private string _value = string.Empty;
    private CallFilterAction _action = CallFilterAction.Reject;
    private string _target = string.Empty;
    private string _comment = string.Empty;
    private DateTimeOffset? _expiresAt;

    public Guid Id { get; init; } = Guid.NewGuid();

    public CallRuleMatch Match
    {
        get => _match;
        set => Set(ref _match, value);
    }

    /// <summary>Номер, префикс или имя категории (<see cref="NumberCategory"/>).</summary>
    public string Value
    {
        get => _value;
        set => Set(ref _value, value);
    }

    public CallFilterAction Action
    {
        get => _action;
        set => Set(ref _action, value);
    }

    public string Target
    {
        get => _target;
        set => Set(ref _target, value);
    }

    public string Comment
    {
        get => _comment;
        set => Set(ref _comment, value);
    }

    public DateTimeOffset? ExpiresAt
    {
        get => _expiresAt;
        set => Set(ref _expiresAt, value);
    }

    /// <summary>Для выпадающих списков «Управления»: строка вместо перечисления.</summary>
    [JsonIgnore]
    public string MatchName
    {
        get => _match.ToString();
        set
        {
            if (Enum.TryParse<CallRuleMatch>(value, out var match) && match != _match)
            {
                Match = match;
                if (match is CallRuleMatch.Category && !Enum.TryParse<NumberCategory>(Value, out _))
                {
                    Value = nameof(NumberCategory.Landline);
                }

                NotifyChanged(nameof(MatchName));
                NotifyChanged(nameof(IsCategory));
            }
        }
    }

    [JsonIgnore]
    public bool IsCategory => _match is CallRuleMatch.Category;

    [JsonIgnore]
    public string ActionName
    {
        get => _action.ToString();
        set
        {
            if (Enum.TryParse<CallFilterAction>(value, out var action))
            {
                Action = action;
                NotifyChanged(nameof(ActionName));
            }
        }
    }

    public CallRuleSetting Copy() => new()
    {
        Id = Id,
        Match = Match,
        Value = Value,
        Action = Action,
        Target = Target,
        Comment = Comment,
        ExpiresAt = ExpiresAt,
    };

    internal CallCondition Condition() => new(Match, Value.Trim());
}

/// <summary>Общий фильтр входящих: правится в Spark (вкладка «Фильтр») или в «Управлении».</summary>
///
/// <remarks>
/// По умолчанию выключен. Из Spark приезжает список предустановок, на которые
/// фильтр распространяется: машина включает его, только если её предустановка
/// в этом списке. Список хранится, а не сводится к флагу, — предустановку
/// машины могут сменить позже, и решение обязано смениться вместе с ней.
/// </remarks>
public sealed class CallFilterSettings : Observable
{
    private bool _isEnabled;
    private IReadOnlyList<string>? _managedPresets;

    /// <summary>Ручной выключатель. Действует, пока фильтр не управляется из Spark.</summary>
    public bool IsEnabled
    {
        get => _isEnabled;
        set => Set(ref _isEnabled, value);
    }

    /// <summary>Предустановки из Spark. <c>null</c> — фильтр настроен на месте.</summary>
    public IReadOnlyList<string>? ManagedPresets
    {
        get => _managedPresets;
        set
        {
            Set(ref _managedPresets, value);
            NotifyChanged(nameof(IsServerManaged));
        }
    }

    [JsonIgnore]
    public bool IsServerManaged => _managedPresets is not null;

    public ObservableCollection<CallRuleSetting> Rules { get; init; } = [];

    public bool IsActiveFor(string presetId)
        => _managedPresets is { } presets ? presets.Contains(presetId, StringComparer.Ordinal) : _isEnabled;

    public IReadOnlyList<CallFilterRule> ToRules()
        => [.. Rules.Where(rule => rule.Value.Trim().Length > 0).Select(rule => new CallFilterRule(rule.Condition(), rule.Action, rule.ExpiresAt))];
}

/// <summary>Личный автоперевод сотрудника: приезжает с конфигурацией рабочего места или правится на месте.</summary>
public sealed class AutoTransferSettings : Observable
{
    private bool _isEnabled;
    private bool _isServerManaged;

    public bool IsEnabled
    {
        get => _isEnabled;
        set => Set(ref _isEnabled, value);
    }

    public bool IsServerManaged
    {
        get => _isServerManaged;
        set => Set(ref _isServerManaged, value);
    }

    public ObservableCollection<CallRuleSetting> Rules { get; init; } = [];

    public IReadOnlyList<AutoTransferRule> ToRules()
        => [.. Rules.Where(rule => rule.Value.Trim().Length > 0).Select(rule => new AutoTransferRule(rule.Condition(), rule.Target))];
}
