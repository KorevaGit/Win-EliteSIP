using System.IO;
using System.Reflection;
using System.Windows.Threading;
using EliteSIP.App.Incoming;
using EliteSIP.App.Panel;
using EliteSIP.App.Settings;
using EliteSIP.App.Shell;
using EliteSIP.Audio;
using EliteSIP.CallHistory;

namespace EliteSIP.App.Tests;

[Collection("Settings popup windows")]
public sealed class HeadsetAttentionTests
{
    [Fact]
    public void Окно_мигает_со_второй_неудачной_проверки_и_гаснет_когда_гарнитура_ожила()
    {
        var path = Path.Combine(Path.GetTempPath(), $"attention-{Guid.NewGuid():N}.db");
        using var history = new CallHistoryStore(new(path));
        try
        {
            WpfHost.Run(() =>
            {
                var panel = new PanelViewModel();
                using var phone = new PhoneService(new AppSettings(), panel, history,
                    new IncomingCallPresenter(_ => { }, () => 0), Dispatcher.CurrentDispatcher, _ => { });
                var calls = new List<bool>();
                phone.HeadsetAttention = calls.Add;
                phone.AttentionSound = () => { };
                typeof(PhoneService).GetField("_audioRepair", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(phone, new AudioRepairTrigger(_ => { }, run: () => true));
                var report = typeof(PhoneService).GetMethod("OnAudioHealth", BindingFlags.Instance | BindingFlags.NonPublic)!;
                void Report(CaptureHealth health) => report.Invoke(phone, [new CaptureProbeResult(health, "220 USB Headset", string.Empty)]);

                Report(CaptureHealth.NoFrames);
                Assert.Empty(calls);
                Assert.NotNull(panel.Activity);

                Report(CaptureHealth.Hung);
                Assert.Equal([true], calls);

                Report(CaptureHealth.NoFrames);
                Assert.Equal([true], calls);

                Report(CaptureHealth.Healthy);
                Assert.Equal([true, false], calls);
                Assert.Null(panel.Activity);
            });
        }
        finally
        {
            history.Dispose();
            File.Delete(path);
        }
    }
}
