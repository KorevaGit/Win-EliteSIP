using System.Collections.ObjectModel;
using EliteSIP.App.Incoming;
using EliteSIP.App.Settings;

namespace EliteSIP.App.Admin;

/// <summary>Черновик фильтра и автоперевода — правится и сохраняется вместе с остальным разделом.</summary>
public sealed partial class AdministrationViewModel
{
    private bool _filterEnabled;
    private bool _transferEnabled;

    public ObservableCollection<CallRuleSetting> FilterRules { get; } = [];

    public ObservableCollection<CallRuleSetting> TransferRules { get; } = [];

    public bool ShowsIncomingFilter => ShowsIncoming && IncomingPage is AdminIncomingPage.Filter;

    public bool ShowsIncomingTransfer => ShowsIncoming && IncomingPage is AdminIncomingPage.Transfer;

    /// <summary>Фильтр управляется из Spark: правка здесь живёт до следующей ревизии.</summary>
    public bool FilterIsServerManaged => _settings.CallFilter.IsServerManaged;

    public bool TransferIsServerManaged => _settings.AutoTransfer.IsServerManaged;

    public bool FilterEnabled
    {
        get => _filterEnabled;
        set
        {
            Set(ref _filterEnabled, value);
            MarkDirty();
        }
    }

    public bool TransferEnabled
    {
        get => _transferEnabled;
        set
        {
            Set(ref _transferEnabled, value);
            MarkDirty();
        }
    }

    public void AddFilterRule() => AddRule(FilterRules, new CallRuleSetting());

    /// <summary>Базовый набор: городские номера РФ — «занято», мобильные проходят.</summary>
    public void AddBaseFilter()
        => AddRule(FilterRules, new CallRuleSetting
        {
            Match = CallRuleMatch.Category,
            Value = nameof(NumberCategory.Landline),
            Action = CallFilterAction.Reject,
        });

    public void AddTransferRule() => AddRule(TransferRules, new CallRuleSetting());

    public void RemoveRule(CallRuleSetting rule)
    {
        if (FilterRules.Remove(rule) || TransferRules.Remove(rule))
        {
            MarkDirty();
        }
    }

    private void AddRule(ObservableCollection<CallRuleSetting> rules, CallRuleSetting rule)
    {
        rule.PropertyChanged += (_, _) => MarkDirty();
        rules.Add(rule);
        MarkDirty();
    }

    private void RevertRouting()
    {
        _filterEnabled = _settings.CallFilter.IsActiveFor(_settings.Panel.PresetID);
        _transferEnabled = _settings.AutoTransfer.IsEnabled;
        CopyRules(_settings.CallFilter.Rules, FilterRules);
        CopyRules(_settings.AutoTransfer.Rules, TransferRules);
        foreach (var name in new[]
        {
            nameof(FilterEnabled), nameof(TransferEnabled), nameof(FilterIsServerManaged), nameof(TransferIsServerManaged),
        })
        {
            NotifyChanged(name);
        }

        void CopyRules(IEnumerable<CallRuleSetting> from, ObservableCollection<CallRuleSetting> to)
        {
            to.Clear();
            foreach (var rule in from)
            {
                var copy = rule.Copy();
                copy.PropertyChanged += (_, _) => MarkDirty();
                to.Add(copy);
            }
        }
    }

    /// <summary>
    /// Ручная правка снимает фильтр с управления Spark до следующей ревизии:
    /// иначе выключатель здесь ничего бы не менял — решал бы список предустановок.
    /// </summary>
    private void SaveRouting()
    {
        var filter = _settings.CallFilter;
        if (filter.IsActiveFor(_settings.Panel.PresetID) != _filterEnabled || !SameRules(filter.Rules, FilterRules))
        {
            filter.ManagedPresets = null;
        }

        filter.IsEnabled = _filterEnabled;
        ReplaceRules(filter.Rules, FilterRules);

        _settings.AutoTransfer.IsEnabled = _transferEnabled;
        ReplaceRules(_settings.AutoTransfer.Rules, TransferRules);

        static void ReplaceRules(ObservableCollection<CallRuleSetting> to, IEnumerable<CallRuleSetting> from)
        {
            to.Clear();
            foreach (var rule in from)
            {
                to.Add(rule.Copy());
            }
        }

        static bool SameRules(IReadOnlyList<CallRuleSetting> a, IReadOnlyList<CallRuleSetting> b)
            => a.Count == b.Count && a.Zip(b).All(pair =>
                pair.First.Match == pair.Second.Match && pair.First.Value == pair.Second.Value
                && pair.First.Action == pair.Second.Action && pair.First.Target == pair.Second.Target
                && pair.First.Comment == pair.Second.Comment && pair.First.ExpiresAt == pair.Second.ExpiresAt);
    }
}
