using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace ZWallpaper.Desktop;

/// <summary>
/// Follows the power state that matters for wallpapers: screen off, running on battery, and Energy
/// Saver (Battery Saver before Windows 11 24H2). Uses power-setting callbacks, so no window or
/// message loop is needed. Windows reports each current value right after registering.
/// <see cref="Changed"/> is raised on a system thread.
/// </summary>
public sealed unsafe class PowerWatcher : IDisposable
{
    // Values are a DWORD after the GUID in POWERBROADCAST_SETTING.
    private static readonly Guid ConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47"); // 0 off, 1 on, 2 dimmed
    private static readonly Guid AcDcPowerSource = new("5D3E9A59-E9D5-4B00-A6BD-FF34FF516548");     // 0 AC, 1 battery, 2 UPS
    private static readonly Guid PowerSavingStatus = new("E00958C0-C213-4ACE-AC77-FECCED2EEEA5");   // Battery Saver: 0 off, 1 on
    // 24H2+: SYSTEM_ENERGY_SAVER_STATUS, 0 unknown, 1 off, 2 standard, 3 high savings. (Checked on a 24H2
    // laptop with Energy Saver off: this reports 1 while Battery Saver status and SYSTEM_POWER_STATUS say off.)
    private static readonly Guid EnergySaverStatus = new("550E8400-E29B-41D4-A716-446655440000");

    private const uint DEVICE_NOTIFY_CALLBACK = 2;
    private const uint PBT_POWERSETTINGCHANGE = 0x8013;

    private readonly List<IntPtr> _registrations = [];
    private GCHandle _self;
    private IntPtr _params;
    private readonly object _gate = new();
    private bool _displayOff, _onBattery, _batterySaver, _energySaver;

    /// <summary>Something below changed.</summary>
    public event Action? Changed;

    /// <summary>The display is off (display sleep, or turned off by the power plan).</summary>
    public bool DisplayOff => Volatile.Read(ref _displayOff);

    /// <summary>Running on battery (or a UPS).</summary>
    public bool OnBattery => Volatile.Read(ref _onBattery);

    /// <summary>Energy Saver / Battery Saver is on.</summary>
    public bool EnergySaver => Volatile.Read(ref _batterySaver) || Volatile.Read(ref _energySaver);

    public PowerWatcher()
    {
        _self = GCHandle.Alloc(this);
        // DEVICE_NOTIFY_SUBSCRIBE_PARAMETERS { callback; context }. Must stay valid until unregistered.
        _params = Marshal.AllocHGlobal(2 * IntPtr.Size);
        Marshal.WriteIntPtr(_params, 0, (IntPtr)(delegate* unmanaged<IntPtr, uint, IntPtr, uint>)&Callback);
        Marshal.WriteIntPtr(_params, IntPtr.Size, GCHandle.ToIntPtr(_self));

        // Energy Saver only exists on newer Windows: a setting that fails to register is just skipped.
        foreach (var setting in new[] { ConsoleDisplayState, AcDcPowerSource, PowerSavingStatus, EnergySaverStatus })
        {
            var guid = setting;
            if (PowerSettingRegisterNotification(&guid, DEVICE_NOTIFY_CALLBACK, _params, out var handle) == 0)
                _registrations.Add(handle);
        }
        if (_registrations.Count == 0)
        {
            Dispose();
            throw new InvalidOperationException("PowerSettingRegisterNotification failed for every power setting");
        }
    }

    [UnmanagedCallersOnly]
    private static uint Callback(IntPtr context, uint type, IntPtr setting)
    {
        try
        {
            if (type != PBT_POWERSETTINGCHANGE || setting == IntPtr.Zero || context == IntPtr.Zero)
                return 0;
            if (GCHandle.FromIntPtr(context).Target is not PowerWatcher watcher)
                return 0;
            // POWERBROADCAST_SETTING { GUID PowerSetting; DWORD DataLength; UCHAR Data[]; }
            var guid = Unsafe.Read<Guid>((void*)setting);
            if (Marshal.ReadInt32(setting, 16) < 4)
                return 0;
            watcher.OnSetting(guid, Marshal.ReadInt32(setting, 20));
        }
        catch
        {
            // An exception escaping a native callback would end the process.
        }
        return 0;
    }

    private void OnSetting(Guid guid, int value)
    {
        bool changed;
        lock (_gate)
        {
            changed = Update(guid, value);
        }
        if (changed)
            Changed?.Invoke();
    }

    private bool Update(Guid guid, int value)
    {
        bool changed;
        if (guid == ConsoleDisplayState)
            changed = Set(ref _displayOff, value == 0);
        else if (guid == AcDcPowerSource)
            changed = Set(ref _onBattery, value != 0);
        else if (guid == PowerSavingStatus)
            changed = Set(ref _batterySaver, value != 0);
        else if (guid == EnergySaverStatus)
            changed = Set(ref _energySaver, value >= 2);
        else
            changed = false;
        return changed;
    }

    private static bool Set(ref bool field, bool value)
    {
        if (field == value)
            return false;
        Volatile.Write(ref field, value);
        return true;
    }

    public void Dispose()
    {
        foreach (var handle in _registrations)
            PowerSettingUnregisterNotification(handle);
        _registrations.Clear();
        if (_params != IntPtr.Zero)
        {
            Marshal.FreeHGlobal(_params);
            _params = IntPtr.Zero;
        }
        if (_self.IsAllocated)
            _self.Free();
    }

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingRegisterNotification(Guid* settingGuid, uint flags, IntPtr recipient, out IntPtr registrationHandle);

    [DllImport("powrprof.dll")]
    private static extern uint PowerSettingUnregisterNotification(IntPtr registrationHandle);
}
