using EliteSIP.App.Shell;
using EliteSIP.Audio;

namespace EliteSIP.App.Tests;

public sealed class HeadsetReturnTests
{
    [Theory]
    [InlineData(AudioDeviceChangeKind.DeviceAdded, "headset", null, null, true)]
    [InlineData(AudioDeviceChangeKind.DeviceStateChanged, "headset", null, AudioDeviceAvailability.Active, true)]
    [InlineData(AudioDeviceChangeKind.DeviceStateChanged, "headset", null, AudioDeviceAvailability.Disabled, false)]
    [InlineData(AudioDeviceChangeKind.DeviceRemoved, "headset", null, null, false)]
    [InlineData(AudioDeviceChangeKind.DeviceAdded, "fallback", null, null, false)]
    [InlineData(AudioDeviceChangeKind.DefaultChanged, "headset", AudioDeviceDirection.Render, null, false)]
    [InlineData(AudioDeviceChangeKind.DefaultChanged, "headset", AudioDeviceDirection.Capture, null, true)]
    [InlineData(AudioDeviceChangeKind.DeviceAdded, "other", null, null, false)]
    public void Проверку_ускоряет_возвращение_нужного_входа(AudioDeviceChangeKind kind, string id,
        AudioDeviceDirection? direction, AudioDeviceAvailability? availability, bool expected)
    {
        Assert.Equal(expected, PhoneService.CanWakeHeadsetCheck(new AudioDeviceChange(kind, id, direction, availability),
            "headset", "fallback"));
    }
}
