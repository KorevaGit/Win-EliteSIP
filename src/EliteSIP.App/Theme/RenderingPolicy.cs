using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;

namespace EliteSIP.App.Theme;

/// <summary>Видеокарта, на которой показан рабочий стол.</summary>
internal sealed record DisplayAdapter(string Name, string DeviceId, string DriverVersion)
{
    /// <summary>AMD (бывшая ATI): PCI-коды 1002 и 1022.</summary>
    public bool IsAmd => DeviceId.Contains("VEN_1002", StringComparison.OrdinalIgnoreCase)
        || DeviceId.Contains("VEN_1022", StringComparison.OrdinalIgnoreCase);

    public override string ToString() => $"{Name}, драйвер {DriverVersion}, {DeviceId}";
}

/// <summary>Чем рисовать окна: видеокартой или процессором.</summary>
///
/// <remarks>
/// Встроенная графика Radeon на ноутбуках Ryzen под Windows 10 оставляет в окнах
/// WPF чёрные прямоугольники при аппаратной отрисовке. Дефект в драйвере, а не в
/// палитре: на тёмном фоне он тот же, только не виден. Поэтому «авто» уводит в
/// программную отрисовку только AMD, а остальные машины не платят процессором
/// за чужой драйвер.
/// </remarks>
internal static class RenderingPolicy
{
    public const string Auto = "auto";
    public const string Hardware = "hardware";
    public const string Software = "software";

    private static readonly Lazy<DisplayAdapter?> Adapter = new(ReadPrimaryAdapter);

    public static DisplayAdapter? PrimaryAdapter => Adapter.Value;

    public static string? Valid(string? value) => value is Auto or Hardware or Software ? value : null;

    /// <summary>Итоговый режим: ключ запуска сильнее настройки, «авто» решает по видеокарте.</summary>
    public static RenderMode Resolve(string? choice, IReadOnlyCollection<string> args, DisplayAdapter? adapter)
    {
        if (args.Contains("--software-rendering")) { return RenderMode.SoftwareOnly; }
        if (args.Contains("--hardware-rendering")) { return RenderMode.Default; }
        return (Valid(choice) ?? Auto) switch
        {
            Software => RenderMode.SoftwareOnly,
            Hardware => RenderMode.Default,
            _ => adapter?.IsAmd == true ? RenderMode.SoftwareOnly : RenderMode.Default,
        };
    }

    /// <summary>Ставит режим всему процессу; уже открытые окна перерисовываются сами.</summary>
    public static RenderMode Apply(string? choice, IReadOnlyCollection<string> args)
    {
        var mode = Resolve(choice, args, PrimaryAdapter);
        RenderOptions.ProcessRenderMode = mode;
        return mode;
    }

    public static string Describe(string? choice, RenderMode mode)
        => $"отрисовка: {mode} (выбор: {Valid(choice) ?? Auto}); WPF tier={RenderCapability.Tier >> 16}; видео: {PrimaryAdapter?.ToString() ?? "не определено"}";

    private static DisplayAdapter? ReadPrimaryAdapter()
    {
        const int attachedToDesktop = 0x1, primary = 0x4;
        DisplayAdapter? attached = null;
        try
        {
            for (uint index = 0; index < 16; index++)
            {
                var device = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
                if (!EnumDisplayDevices(null, index, ref device, 0)) { break; }
                if ((device.Flags & attachedToDesktop) == 0) { continue; }
                var adapter = new DisplayAdapter(device.DeviceString, device.DeviceId, DriverVersion(device.DeviceKey));
                if ((device.Flags & primary) != 0) { return adapter; }
                attached ??= adapter;
            }
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException) { }
        return attached;
    }

    private static string DriverVersion(string deviceKey)
    {
        const string prefix = @"\Registry\Machine\";
        if (!deviceKey.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) { return "?"; }
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(deviceKey[prefix.Length..]);
            return key?.GetValue("DriverVersion") as string ?? "?";
        }
        catch (Exception error) when (error is System.Security.SecurityException or UnauthorizedAccessException or System.IO.IOException)
        {
            return "?";
        }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        public int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string DeviceName;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceString;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceId;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string DeviceKey;
    }

    [DllImport("user32.dll", EntryPoint = "EnumDisplayDevicesW", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayDevices(string? device, uint index, ref DisplayDevice info, uint flags);
}
