using EliteSIP.Updater;

namespace EliteSIP.Updater.Tests;

public sealed class UsbAudioPowerTests
{
    private static UsbAudioPower.UsbInstance Usb(string device, string instance, params string[] ids) => new(device, instance, ids);

    [Fact]
    public void Гарнитура_берётся_целиком_родитель_и_все_интерфейсы()
    {
        var targets = UsbAudioPower.AudioTargets(
        [
            Usb("VID_0D8C&PID_0014", "5&1a2b", @"USB\DevClass_00&SubClass_00", @"USB\COMPOSITE"),
            Usb("VID_0D8C&PID_0014&MI_00", "6&3c4d&0&0000", @"USB\Class_01&SubClass_01&Prot_00", @"USB\Class_01"),
            Usb("VID_0D8C&PID_0014&MI_03", "6&3c4d&0&0003", @"USB\Class_03&SubClass_00&Prot_00", @"USB\Class_03"),
            Usb("VID_046D&PID_C52B", "7&9", @"USB\Class_03&SubClass_01", @"USB\Class_03"),
            Usb("ROOT_HUB30", "4&1", @"USB\ROOT_HUB30"),
        ]);

        Assert.Equal(
            ["VID_0D8C&PID_0014", "VID_0D8C&PID_0014&MI_00", "VID_0D8C&PID_0014&MI_03"],
            targets.Select(target => target.Device));
    }

    [Fact]
    public void Без_звуковых_устройств_ничего_не_трогается()
        => Assert.Empty(UsbAudioPower.AudioTargets([Usb("VID_046D&PID_C52B", "7&9", @"USB\Class_03")]));

    [Fact]
    public void Каждый_новый_экземпляр_той_же_гарнитуры_тоже_берётся()
    {
        var targets = UsbAudioPower.AudioTargets(
        [
            Usb("VID_0D8C&PID_0014&MI_00", "6&aaaa&0&0000", @"USB\Class_01"),
            Usb("VID_0D8C&PID_0014&MI_00", "6&bbbb&0&0000", @"USB\Class_01"),
        ]);

        Assert.Equal(2, targets.Count);
    }
}
