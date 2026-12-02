namespace EliteSIP.Audio;

/// <summary>
/// Запасной звук на время, пока гарнитура не отвечает: встроенная карта
/// компьютера — её микрофон и её колонки.
/// </summary>
///
/// <remarks>
/// Берётся только встроенное: другой USB — скорее всего, та же зависшая
/// гарнитура под другим именем, камера слышит комнату, HDMI — монитор без
/// микрофона. Переход временный и только для идущего звонка: системные
/// устройства не меняются, следующий звонок снова начинается с гарнитуры.
/// Эхоподавление на колонках включает тракт сам — по форм-фактору вывода.
/// </remarks>
public static class AudioFallback
{
    public sealed record Choice(AudioDevice Capture, AudioDevice Render);

    public static Choice? Find() => Pick(
        AudioDeviceCatalog.Devices(AudioDeviceDirection.Capture),
        AudioDeviceCatalog.Devices(AudioDeviceDirection.Render));

    internal static Choice? Pick(IReadOnlyList<AudioDevice> captures, IReadOnlyList<AudioDevice> renders)
    {
        AudioDevice? capture = captures.FirstOrDefault(device => IsBuiltIn(device) && !AudioDeviceCatalog.IsCamera(device.Name));
        AudioDevice? render = renders.FirstOrDefault(IsBuiltIn);
        return capture is null || render is null ? null : new Choice(capture, render);
    }

    private static bool IsBuiltIn(AudioDevice device) =>
        device.Availability == AudioDeviceAvailability.Active && device.Transport == AudioTransport.BuiltIn;
}
