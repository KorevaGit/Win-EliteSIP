using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using EliteSIP.AdminAccess;
using EliteSIP.App.Admin;
using EliteSIP.App.Incoming;
using EliteSIP.App.Settings;
using EliteSIP.App.Theme;

namespace EliteSIP.App.Tests;

[Collection("Settings popup windows")]
public sealed class AdministrationRoutingTests
{
    [Fact]
    public void Фильтр_и_автоперевод_правятся_черновиком_и_сохраняются()
    {
        var settings = new AppSettings();
        var model = new AdministrationViewModel(settings, new AdminAccessState());

        model.FilterEnabled = true;
        model.AddBaseFilter();
        model.AddFilterRule();
        model.FilterRules[1].Value = "4996719746";
        model.FilterRules[1].ActionName = nameof(CallFilterAction.Silent);
        model.TransferEnabled = true;
        model.AddTransferRule();
        model.TransferRules[0].Value = "9061993910";
        model.TransferRules[0].Target = "712";

        Assert.Empty(settings.CallFilter.Rules);
        model.Save();

        Assert.True(settings.CallFilter.IsActiveFor(string.Empty));
        Assert.Equal([CallFilterAction.Reject, CallFilterAction.Silent], settings.CallFilter.ToRules().Select(rule => rule.Action));
        Assert.Equal("712", CallRules.TransferTarget(settings.AutoTransfer.ToRules(), "89061993910"));
        Assert.True(settings.AutoTransfer.IsEnabled);
    }

    [Fact]
    public void Правка_фильтра_из_Spark_на_месте_снимает_управление_до_новой_ревизии()
    {
        var settings = new AppSettings();
        settings.Panel.PresetID = "p-2";
        settings.CallFilter.ManagedPresets = ["p-1"];
        settings.CallFilter.Rules.Add(new CallRuleSetting { Match = CallRuleMatch.Category, Value = "Landline" });

        var untouched = new AdministrationViewModel(settings, new AdminAccessState());
        Assert.False(untouched.FilterEnabled);
        untouched.Save();
        Assert.True(settings.CallFilter.IsServerManaged);

        var edited = new AdministrationViewModel(settings, new AdminAccessState()) { FilterEnabled = true };
        edited.Save();
        Assert.False(settings.CallFilter.IsServerManaged);
        Assert.True(settings.CallFilter.IsActiveFor("p-2"));
    }

    [Theory]
    [InlineData(AdminIncomingPage.Filter)]
    [InlineData(AdminIncomingPage.Transfer)]
    public void Страницы_правил_умещаются_в_окно(AdminIncomingPage page) => WpfHost.Run(() =>
    {
        using var appearance = new AppearanceService(Application.Current);
        var model = new AdministrationViewModel(new AppSettings(), new AdminAccessState());
        model.AddBaseFilter();
        model.AddFilterRule();
        model.AddTransferRule();
        var window = new AdministrationWindow(model, appearance) { Width = 740, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            window.Show();
            model.Section = AdminSectionKind.Incoming;
            model.IncomingPage = page;
            window.UpdateLayout();
            Assert.True(page is AdminIncomingPage.Filter ? model.ShowsIncomingFilter : model.ShowsIncomingTransfer);
            var root = (FrameworkElement)window.Content;
            var boxes = Walk(root).OfType<TextBox>().Where(box => box.IsVisible).ToArray();
            Assert.NotEmpty(boxes);
            Assert.All(boxes, box => Assert.True(box.TranslatePoint(new Point(box.ActualWidth, 0), root).X <= root.ActualWidth + 1));
        }
        finally { model.Revert(); window.Close(); }
    });

    private static IEnumerable<DependencyObject> Walk(DependencyObject root)
    {
        yield return root;
        for (var index = 0; index < VisualTreeHelper.GetChildrenCount(root); index++)
        {
            foreach (var child in Walk(VisualTreeHelper.GetChild(root, index)))
            {
                yield return child;
            }
        }
    }
}
