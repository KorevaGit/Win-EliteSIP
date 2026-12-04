using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace EliteSIP.Updater;

/// <summary>
/// Не даёт Windows обесточивать USB-гарнитуры: ни выборочной приостановкой
/// USB в схеме питания, ни экономией питания у самого устройства.
/// </summary>
///
/// <remarks>
/// Гарнитуры колл-центра после простоя и сна просыпаются с немым микрофоном
/// во всей системе, и лечит только переподключение (RDHM90J, декабрь 2026).
/// Права на это есть только у SYSTEM, поэтому — здесь. Применяется на каждом
/// такте, а не однажды: переподключённую гарнитуру Windows ставит заново
/// новым экземпляром («5- 220 USB Headset»), и прежние значения к нему не
/// относятся. Пишется только то, что отличается, и в журнал — только это.
/// Значения устройства вступают в силу при его следующем запуске:
/// переподключении, перезагрузке или перезапуске устройства.
/// </remarks>
internal static class UsbAudioPower
{
    private const string UsbEnum = @"SYSTEM\CurrentControlSet\Enum\USB";
    private const string AudioClass = @"USB\Class_01";

    internal static readonly string[] DeviceValues =
        ["EnhancedPowerManagementEnabled", "AllowIdleIrpInD3", "SelectiveSuspendEnabled"];

    private static readonly Guid UsbSubgroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
    private static readonly Guid UsbSelectiveSuspend = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

    internal sealed record UsbInstance(string Device, string Instance, IReadOnlyList<string> CompatibleIds);

    internal static void Enforce(UpdaterLog log)
    {
        try { EnforcePowerPlan(log); }
        catch (Exception error) when (error is Win32Exception or DllNotFoundException or EntryPointNotFoundException)
        {
            log.Write($"питание USB: схема не изменена ({error.Message})");
        }

        try { EnforceDevices(log); }
        catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
        {
            log.Write($"питание USB: устройства не изменены ({error.Message})");
        }
    }

    /// <summary>
    /// Экземпляры, которым надо запретить экономию: все интерфейсы и
    /// составной родитель тех USB-устройств, у которых есть звуковой интерфейс.
    /// </summary>
    internal static IReadOnlyList<UsbInstance> AudioTargets(IEnumerable<UsbInstance> instances)
    {
        var all = instances.ToList();
        var audio = all
            .Where(item => item.CompatibleIds.Any(id => id.StartsWith(AudioClass, StringComparison.OrdinalIgnoreCase)))
            .Select(item => BaseDevice(item.Device))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return [.. all.Where(item => audio.Contains(BaseDevice(item.Device)))];
    }

    internal static string BaseDevice(string device)
    {
        int interfaceMark = device.IndexOf("&MI_", StringComparison.OrdinalIgnoreCase);
        return interfaceMark < 0 ? device : device[..interfaceMark];
    }

    /// <summary>Все USB-экземпляры из реестра, в том числе давно отключённые.</summary>
    internal static List<UsbInstance> ReadInstances()
    {
        var instances = new List<UsbInstance>();
        using RegistryKey? usb = Registry.LocalMachine.OpenSubKey(UsbEnum);
        if (usb is null) { return instances; }

        foreach (string device in usb.GetSubKeyNames())
        {
            using RegistryKey? deviceKey = usb.OpenSubKey(device);
            if (deviceKey is null) { continue; }
            foreach (string instance in deviceKey.GetSubKeyNames())
            {
                using RegistryKey? instanceKey = deviceKey.OpenSubKey(instance);
                string[] ids = instanceKey?.GetValue("CompatibleIDs") as string[] ?? [];
                instances.Add(new UsbInstance(device, instance, ids));
            }
        }

        return instances;
    }

    private static void EnforceDevices(UpdaterLog log)
    {
        foreach (UsbInstance target in AudioTargets(ReadInstances()))
        {
            string path = $@"{UsbEnum}\{target.Device}\{target.Instance}\Device Parameters";
            try
            {
                using RegistryKey? current = Registry.LocalMachine.OpenSubKey(path);
                var changed = DeviceValues.Where(name => current?.GetValue(name) is not int value || value != 0).ToList();
                if (changed.Count == 0) { continue; }

                using RegistryKey parameters = Registry.LocalMachine.CreateSubKey(path, writable: true);
                foreach (string name in changed) { parameters.SetValue(name, 0, RegistryValueKind.DWord); }
                log.Write($@"питание USB: экономия выключена у {target.Device}\{target.Instance} ({string.Join(", ", changed)})");
            }
            catch (Exception error) when (error is UnauthorizedAccessException or System.Security.SecurityException or IOException)
            {
                log.Write($@"питание USB: настройка {target.Device}\{target.Instance} не применена (0x{error.HResult:X8}: {error.Message})");
            }
        }
    }

    private static void EnforcePowerPlan(UpdaterLog log)
    {
        Check(PowerGetActiveScheme(0, out nint schemePointer));
        try
        {
            Guid scheme = Marshal.PtrToStructure<Guid>(schemePointer);
            Guid subgroup = UsbSubgroup;
            Guid setting = UsbSelectiveSuspend;

            Check(PowerReadACValueIndex(0, ref scheme, ref subgroup, ref setting, out uint ac));
            Check(PowerReadDCValueIndex(0, ref scheme, ref subgroup, ref setting, out uint dc));
            if (ac == 0 && dc == 0) { return; }

            Check(PowerWriteACValueIndex(0, ref scheme, ref subgroup, ref setting, 0));
            Check(PowerWriteDCValueIndex(0, ref scheme, ref subgroup, ref setting, 0));
            Check(PowerSetActiveScheme(0, ref scheme));
            log.Write($"питание USB: временное отключение USB-порта выключено в схеме {scheme}");
        }
        finally
        {
            _ = LocalFree(schemePointer);
        }
    }

    private static void Check(uint error)
    {
        if (error != 0) { throw new Win32Exception((int)error); }
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerGetActiveScheme(nint root, out nint scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSetActiveScheme(nint root, ref Guid scheme);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadACValueIndex(nint root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerReadDCValueIndex(nint root, ref Guid scheme, ref Guid subgroup, ref Guid setting, out uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteACValueIndex(nint root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);

    [DllImport("powrprof.dll")]
    private static extern uint PowerWriteDCValueIndex(nint root, ref Guid scheme, ref Guid subgroup, ref Guid setting, uint value);

    [DllImport("kernel32.dll")]
    private static extern nint LocalFree(nint memory);
}
