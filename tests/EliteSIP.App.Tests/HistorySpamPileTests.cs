using System.IO;
using System.Windows.Media.Imaging;
using EliteSIP.App.History;
using EliteSIP.App.Theme;
using EliteSIP.CallHistory;

namespace EliteSIP.App.Tests;

public sealed class HistorySpamPileTests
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
        store.Finish(record.Id, "test", outcome, at.AddSeconds(1));
    }

    [Fact]
    public void Спам_ложится_в_стопку_по_номеру_и_дню_и_не_числится_пропущенным() => WpfHost.Run(() =>
    {
        var path = Path.Combine(Path.GetTempPath(), $"elitesip-spam-{Guid.NewGuid():N}.db");
        try
        {
            using var store = new CallHistoryStore(new CallHistoryStore.Settings(path));
            var profile = Guid.NewGuid();
            var today = DateTimeOffset.Now.Date.AddHours(12);
            Add(store, profile, "4996719746", today.AddMinutes(1), CallOutcome.Filtered);
            Add(store, profile, "84996719746", today.AddMinutes(2), CallOutcome.Filtered);
            Add(store, profile, "+74996719746", today.AddMinutes(3), CallOutcome.Filtered);
            Add(store, profile, "4951234567", today.AddMinutes(4), CallOutcome.Filtered);
            Add(store, profile, "9061993910", today.AddMinutes(5), CallOutcome.Missed);
            Add(store, profile, "4996719746", today.AddDays(-1), CallOutcome.Filtered);
            store.Flush();

            var model = new CallHistoryViewModel(store, profile, "176", false, () => 30);
            model.Reload();

            Assert.Equal(2, model.Days.Count);
            var first = model.Days[0];
            Assert.Equal(["9061993910"], first.Records.Select(r => r.Number));
            Assert.Equal("9061993910", HistoryPresentation.Title(first.Records[0], "176", false));
            Assert.Equal([("4951234567", 1), ("4996719746", 3)], first.Spam.Select(p => (p.Number, p.Count)));
            Assert.Equal([("4996719746", 1)], model.Days[1].Spam.Select(p => (p.Number, p.Count)));
            Assert.Empty(model.Days[1].Records);

            // В «Пропущенных» спама нет.
            Assert.Equal(["9061993910"], store.Records(new HistoryScope(profile), HistoryFilter.Missed).Select(r => r.Number));

            using var appearance = new AppearanceService(System.Windows.Application.Current);
            var window = new CallHistoryWindow(model, appearance);
            WpfHost.Layout(window, 720, 520);
            BitmapSource image = window.CreateSnapshot();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var file = File.Create(Path.Combine(Path.GetTempPath(), "elitesip-spam-pile.png"));
            encoder.Save(file);
            window.Close();
        }
        finally
        {
            File.Delete(path);
        }
    });
}
