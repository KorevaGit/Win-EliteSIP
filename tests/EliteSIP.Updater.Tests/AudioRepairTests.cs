using EliteSIP.Updater;

namespace EliteSIP.Updater.Tests;

public sealed class AudioRepairTests
{
    private static readonly DateTime Now = new(2026, 12, 2, 6, 0, 0, DateTimeKind.Utc);

    private static UsbAudioPower.UsbInstance Usb(string device, string instance, params string[] ids) => new(device, instance, ids);

    [Fact]
    public void Не_чаще_раза_в_две_минуты_и_не_больше_пяти_в_час()
    {
        Assert.True(AudioRepair.IsAllowed([], Now, out _));
        Assert.False(AudioRepair.IsAllowed([Now.AddSeconds(-90)], Now, out _));
        Assert.True(AudioRepair.IsAllowed([Now.AddMinutes(-3)], Now, out _));

        DateTime[] busy = [Now.AddMinutes(-50), Now.AddMinutes(-40), Now.AddMinutes(-30), Now.AddMinutes(-20), Now.AddMinutes(-10)];
        Assert.False(AudioRepair.IsAllowed(busy, Now, out var why));
        Assert.Contains("5", why);
        Assert.True(AudioRepair.IsAllowed([.. busy.Select(moment => moment.AddMinutes(-15))], Now, out _));
    }

    [Fact]
    public void Отметка_из_будущего_не_запирает_ремонт()
        => Assert.True(AudioRepair.IsAllowed([Now.AddDays(1)], Now, out _));

    [Fact]
    public void Перезапускается_составной_родитель_гарнитуры_а_не_мышь()
    {
        var parents = AudioRepair.Parents(
        [
            Usb("VID_0D8C&PID_0014", "5&1a2b", @"USB\COMPOSITE"),
            Usb("VID_0D8C&PID_0014&MI_00", "6&3c4d&0&0000", @"USB\Class_01&SubClass_01"),
            Usb("VID_0D8C&PID_0014&MI_03", "6&3c4d&0&0003", @"USB\Class_03"),
            Usb("VID_046D&PID_C52B", "7&9", @"USB\Class_03"),
        ]);

        Assert.Equal([@"USB\VID_0D8C&PID_0014\5&1a2b"], parents);
    }

    [Fact]
    public void Без_составного_родителя_перезапускается_само_звуковое_устройство()
        => Assert.Equal(
            [@"USB\VID_1234&PID_0001&MI_00\6&aa&0&0000"],
            AudioRepair.Parents([Usb("VID_1234&PID_0001&MI_00", "6&aa&0&0000", @"USB\Class_01")]));
}
