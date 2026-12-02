using EliteSIP.App.Incoming;

namespace EliteSIP.App.Tests;

public sealed class CallRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData("74991234567", "Входящий на HR Ростелеком связь", false, true)]
    [InlineData("74991234567", "Входящий на HR Ростелеком связь", true, false)]
    [InlineData("712", "Входящий на HR Ростелеком связь", false, false)]
    [InlineData("716", "Коллега", false, true)]
    public void Подпись_линии_не_исключает_вызов_из_фильтра(string number, string name, bool autoAnswer, bool expected)
    {
        var subject = IncomingCallSubject.Classify(number, name, autoAnswer, "712", false);
        Assert.Equal(expected, subject.CanFilter(autoAnswer));
    }

    [Theory]
    [InlineData("9061993910", NumberCategory.Mobile)]
    [InlineData("89061993910", NumberCategory.Mobile)]
    [InlineData("+7 906 199-39-10", NumberCategory.Mobile)]
    [InlineData("4996719746", NumberCategory.Landline)]
    [InlineData("3433568983", NumberCategory.Landline)]
    [InlineData("8622123456", NumberCategory.Landline)]
    [InlineData("88001234567", NumberCategory.TollFree)]
    [InlineData("8001234567", NumberCategory.TollFree)]
    [InlineData("176", NumberCategory.Internal)]
    [InlineData("2929", NumberCategory.Internal)]
    [InlineData("+375291234567", NumberCategory.International)]
    [InlineData("0037529123456", NumberCategory.International)]
    [InlineData("7012345678", NumberCategory.International)]
    [InlineData("anonymous", NumberCategory.Hidden)]
    [InlineData("", NumberCategory.Hidden)]
    [InlineData(null, NumberCategory.Hidden)]
    [InlineData("091112", NumberCategory.Other)]
    public void Номер_относится_к_своей_категории(string? number, NumberCategory expected)
        => Assert.Equal(expected, CallRules.Categorize(number));

    [Theory]
    [InlineData("9061993910")]
    [InlineData("89061993910")]
    [InlineData("+79061993910")]
    public void Один_номер_в_любой_записи_равен_себе(string written)
        => Assert.True(CallRules.Matches(new(CallRuleMatch.Number, "8 (906) 199-39-10"), written));

    [Fact]
    public void Базовый_фильтр_пропускает_мобильный_и_блокирует_городской()
    {
        CallFilterRule[] rules = [new(new(CallRuleMatch.Category, "Landline"), CallFilterAction.Reject)];
        Assert.Null(CallRules.Filter(rules, "9061993910", Now));
        Assert.Equal(CallFilterAction.Reject, CallRules.Filter(rules, "4996719746", Now)?.Action);
    }

    [Fact]
    public void Срабатывает_первое_правило_и_ручное_исключение_стоит_выше_категории()
    {
        CallFilterRule[] rules =
        [
            new(new(CallRuleMatch.Number, "4996719746"), CallFilterAction.Silent),
            new(new(CallRuleMatch.Category, "landline"), CallFilterAction.Reject),
        ];
        Assert.Equal(CallFilterAction.Silent, CallRules.Filter(rules, "84996719746", Now)?.Action);
        Assert.Equal(CallFilterAction.Reject, CallRules.Filter(rules, "4996719700", Now)?.Action);
    }

    [Fact]
    public void Истёкшее_правило_не_действует()
    {
        CallFilterRule[] rules = [new(new(CallRuleMatch.Number, "9061993910"), CallFilterAction.Reject, Now.AddMinutes(-1))];
        Assert.Null(CallRules.Filter(rules, "9061993910", Now));
    }

    [Theory]
    [InlineData("862", "8622123456", true)]
    [InlineData("+7862", "+78622123456", true)]
    [InlineData("918123", "89181234567", true)]
    [InlineData("918123", "9181240000", false)]
    [InlineData("862", "anonymous", false)]
    public void Префикс_сравнивается_в_национальном_виде(string prefix, string caller, bool expected)
        => Assert.Equal(expected, CallRules.Matches(new(CallRuleMatch.Prefix, prefix), caller));

    [Fact]
    public void Автоперевод_берёт_цель_первого_подходящего_правила()
    {
        AutoTransferRule[] rules =
        [
            new(new(CallRuleMatch.Number, "9061993910"), " 712 "),
            new(new(CallRuleMatch.Prefix, "906"), "800"),
            new(new(CallRuleMatch.Prefix, "4"), ""),
        ];
        Assert.Equal("712", CallRules.TransferTarget(rules, "89061993910"));
        Assert.Equal("800", CallRules.TransferTarget(rules, "9060000000"));
        Assert.Null(CallRules.TransferTarget(rules, "4996719746"));
    }
}
