using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;
using Windows.Gaming.Input;

namespace C0n50le.Services;

public enum DeviceKind { Controller, Mouse, Keyboard, Headset, Other }

/// <summary>A connected input device and its charge, 0–100, or null when it is connected but tells no charge.</summary>
public sealed record DeviceBattery(string Name, int? Percent, DeviceKind Kind)
{
    public bool IsController => Kind == DeviceKind.Controller;
}

/// <summary>
/// The connected input devices and their charge for the home widget. Bluetooth devices report theirs through Windows
/// (controllers, mice, keyboards, headsets), Xbox controllers on the wireless adapter through XInput, and the
/// controllers Windows says nothing about (a DualSense, a Switch pad) are asked directly, and listed even without one.
/// Mice and keyboards on a USB receiver (2.4 GHz) don't tell Windows their charge: only their maker's software knows it.
/// </summary>
public static class DeviceBatteries
{
    // DEVPKEY_Bluetooth_Battery: the level Windows shows in Settings for Bluetooth devices.
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";
    // DEVPKEY_Device_IsConnected: whether the device is connected right now, not only paired.
    private const string ConnectedKey = "{83DA6326-97A6-4088-9453-A1923F573B29} 15";

    public static async Task<List<DeviceBattery>> ReadAsync()
    {
        var found = new List<DeviceBattery>();
        try
        {
            var devices = await DeviceInformation.FindAllAsync("System.Devices.Present:=System.StructuredQueryType.Boolean#True",
                [BatteryKey, ConnectedKey], DeviceInformationKind.Device);
            foreach (var device in devices)
            {
                if (!device.Properties.TryGetValue(BatteryKey, out var value) || value is not IConvertible number) continue;
                // A paired device that is off is still "present", with the charge it had the last time: leave it out.
                if (device.Properties.TryGetValue(ConnectedKey, out var connected) && connected is false) continue;
                int level;
                try { level = number.ToInt32(null); }
                catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { continue; }
                var name = device.Name.Trim();
                if (name.Length == 0) continue;
                found.Add(new DeviceBattery(ShortName(name), Math.Clamp(level, 0, 100), KindOf(name)));
            }
        }
        catch (Exception ex) { AppLog.Write($"Batterie: {ex.Message}"); }

        // Xbox controllers on the wireless adapter don't show up above: XInput tells their level in four steps.
        if (!found.Any(device => device.IsController))
            for (uint slot = 0; slot < 4; slot++)
            {
                try
                {
                    if (XInputGetBatteryInformation(slot, 0, out var info) != 0) continue;
                    // 0 disconnected, 1 wired (no battery to show), 3 alkaline, 4 rechargeable.
                    if (info.Type is 0 or 1 or 0xFF) continue;
                    found.Add(new DeviceBattery("Xbox", info.Level switch { 0 => 5, 1 => 30, 2 => 65, _ => 100 }, DeviceKind.Controller));
                }
                catch (DllNotFoundException) { break; }
            }

        // The other connected controllers: their own battery report when they give one, else just their name.
        try
        {
            var pads = RawGameController.RawGameControllers;
            foreach (var pad in pads)
            {
                try
                {
                    var name = pad.HardwareVendorId switch
                    {
                        0x054c => "DualSense",
                        0x057e => "Nintendo",
                        0x045e => "Xbox",
                        _ => ShortName(pad.DisplayName ?? "")
                    };
                    if (pad.HardwareVendorId == 0x054c && pad.HardwareProductId is 0x05c4 or 0x09cc) name = "DualShock 4";
                    if (name.Length == 0 || found.Any(device => device.IsController && device.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase)))
                        continue;
                    found.Add(new DeviceBattery(name, Percent(pad.TryGetBatteryReport()), DeviceKind.Controller));
                }
                catch (Exception ex) when (ex is COMException or InvalidOperationException or ArgumentException) { }
            }
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or InvalidCastException) { }

        // Controllers first, then the rest, at most three: the widget is small.
        return [.. found.DistinctBy(device => device.Name).OrderByDescending(device => device.IsController).ThenBy(device => device.Name).Take(3)];
    }

    private static int? Percent(Windows.Devices.Power.BatteryReport? report)
    {
        if (report?.RemainingCapacityInMilliwattHours is not { } remaining || report.FullChargeCapacityInMilliwattHours is not { } full || full <= 0)
            return null;
        return Math.Clamp((int)Math.Round(100.0 * remaining / full), 0, 100);
    }

    /// <summary>"Xbox Wireless Controller" → "Xbox": the widget has room for a word or two.</summary>
    internal static string ShortName(string name)
    {
        foreach (var tail in new[] { " Wireless Controller", " Controller", " Wireless" })
            if (name.EndsWith(tail, StringComparison.OrdinalIgnoreCase) && name.Length > tail.Length) return name[..^tail.Length].Trim();
        return name.Trim();
    }

    private static DeviceKind KindOf(string name)
    {
        bool Has(params string[] words) => words.Any(word => name.Contains(word, StringComparison.OrdinalIgnoreCase));
        if (Has("controller", "gamepad", "DualSense", "DUALSHOCK", "Joy-Con", "Pro Controller")) return DeviceKind.Controller;
        if (Has("mouse", "trackball", "trackpad")) return DeviceKind.Mouse;
        if (Has("keyboard", "tastiera", "keys")) return DeviceKind.Keyboard;
        if (Has("headset", "headphone", "buds", "cuffie", "airpods", "audio")) return DeviceKind.Headset;
        return DeviceKind.Other;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryInformation { public byte Type, Level; }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetBatteryInformation(uint user, byte deviceType, out BatteryInformation information);
}
