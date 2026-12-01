using System.IO;
using System.Windows.Media.Imaging;
using EliteSIP.App.History;
using EliteSIP.App.Theme;
using EliteSIP.CallHistory;

namespace EliteSIP.App.Tests;

public sealed class HistorySpamTabTests
{
    private static void Add(CallHistoryStore store, Guid profile, string number, DateTimeOffset at, CallOutcome outcome)
    {
        var record = new CallRecord
        {
            CallId = Guid.NewGuid().ToString("N"),
            Direction = CallDirection.Incoming,
            Number = number,
            ProfileId = profile,
            StartedAt = at,
        };
        store.Begin(record);
        if (outcome is CallOutcome.Completed)
        {
            store.MarkAnswered(record.Id, at.AddSeconds(1));
        }

        store.Finish(record.Id, "test", outcome, at.AddSeconds(1));
    }

    private static void Snapshot(CallHistoryViewModel model, string name)
    {
        using var appearance = new AppearanceService(System.Windows.Application.Current);
        var window = new CallHistoryWindow(model, appearance);
        // Окно показывается по-настоящему: заголовок строки привязан к окну
        // через AncestorType, а Layout его от окна отцепляет.
        window.Width = 780;
        window.Height = 560;
        window.ShowActivated = false;
        window.ShowInTaskbar = false;
        window.Show();
        window.UpdateLayout();
        BitmapSource image = window.CreateSnapshot();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var file = File.Create(Path.Combine(Path.GetTempPath(), name));
        encoder.Save(file);
        window.Close();
    }

    [Fact]
    public void Спам_живёт_в_своей_вкладке_и_не_попадает_в_остальные_списки() => WpfHost.Run(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"elitesip-spam-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new CallHistoryStore(new CallHistoryStore.Settings(path));
            var profile = Guid.NewGuid();
            var today = DateTimeOffset.Now.Date.AddHours(12);
            Add(store, profile, "3433568983", today.AddMinutes(1), CallOutcome.Filtered);
            Add(store, profile, "4996719746", today.AddMinutes(2), CallOutcome.Filtered);
            Add(store, profile, "3433568983", today.AddMinutes(3), CallOutcome.Filtered);
            Add(store, profile, "9061993910", today.AddMinutes(5), CallOutcome.Missed);
            Add(store, profile, "9161234567", today.AddMinutes(6), CallOutcome.Completed);
            Add(store, profile, "4996719746", today.AddDays(-1), CallOutcome.Filtered);
            store.Flush();

            var scope = new HistoryScope(profile);
            Assert.Equal(["9161234567", "9061993910"], store.Records(scope, HistoryFilter.All).Select(r => r.Number));
            Assert.Equal(["9161234567", "9061993910"], store.Records(scope, HistoryFilter.Incoming).Select(r => r.Number));
            Assert.Equal(["9061993910"], store.Records(scope, HistoryFilter.Missed).Select(r => r.Number));
            Assert.Equal(4, store.Records(scope, HistoryFilter.Spam).Count);

            var model = new CallHistoryViewModel(store, profile, "176", false, () => 30);
            Assert.Contains(model.Filters, item => item.Filter == HistoryFilter.Spam && item.Title == "Спам");
            Assert.DoesNotContain(model.Days.SelectMany(day => day.Records), r => r.OutcomeCode is CallOutcome.Filtered);
            Snapshot(model, "elitesip-history-all.png");

            model.Filter = HistoryFilter.Spam;
            Assert.All(model.Days.SelectMany(day => day.Records), r => Assert.Equal(CallOutcome.Filtered, r.OutcomeCode));
            Assert.Equal(4, model.Days.Sum(day => day.Records.Count));
            Assert.Equal("Спам", CallOutcome.Filtered.Title());
            Snapshot(model, "elitesip-history-spam.png");
        }
        finally
        {
            File.Delete(path);
        }
    });
}
