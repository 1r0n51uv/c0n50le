using System.Runtime.InteropServices;
using Windows.Devices.Enumeration;

namespace C0n50le.Services;

/// <summary>A connected input device and its charge, 0–100 (null when it says only "low", "medium"…, see Level).</summary>
public sealed record DeviceBattery(string Name, int Percent, bool IsController);

/// <summary>
/// The charge of the connected input devices for the home widget: Bluetooth devices report theirs through Windows
/// (controllers, mice, keyboards, headsets), Xbox controllers on the wireless adapter through XInput.
/// </summary>
public static class DeviceBatteries
{
    // DEVPKEY_Bluetooth_Battery: the level Windows shows in Settings for Bluetooth devices.
    private const string BatteryKey = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2";

    public static async Task<List<DeviceBattery>> ReadAsync()
    {
        var found = new List<DeviceBattery>();
        try
        {
            var devices = await DeviceInformation.FindAllAsync("System.Devices.Present:=System.StructuredQueryType.Boolean#True",
                [BatteryKey], DeviceInformationKind.Device);
            foreach (var device in devices)
            {
                if (!device.Properties.TryGetValue(BatteryKey, out var value) || value is not IConvertible number) continue;
                int level;
                try { level = number.ToInt32(null); }
                catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException) { continue; }
                var name = device.Name.Trim();
                if (name.Length == 0) continue;
                found.Add(new DeviceBattery(name, Math.Clamp((int)level, 0, 100), IsGamepad(name)));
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
                    found.Add(new DeviceBattery($"Controller {slot + 1}", info.Level switch { 0 => 5, 1 => 30, 2 => 65, _ => 100 }, true));
                }
                catch (DllNotFoundException) { break; }
            }
        // Controllers first, then the rest, at most three: the widget is small.
        return [.. found.DistinctBy(device => device.Name).OrderByDescending(device => device.IsController).ThenBy(device => device.Name).Take(3)];
    }

    private static bool IsGamepad(string name) =>
        name.Contains("controller", StringComparison.OrdinalIgnoreCase) || name.Contains("gamepad", StringComparison.OrdinalIgnoreCase)
        || name.Contains("DualSense", StringComparison.OrdinalIgnoreCase) || name.Contains("DUALSHOCK", StringComparison.OrdinalIgnoreCase)
        || name.Contains("Joy-Con", StringComparison.OrdinalIgnoreCase) || name.Contains("Pro Controller", StringComparison.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential)]
    private struct BatteryInformation { public byte Type, Level; }

    [DllImport("xinput1_4.dll")]
    private static extern uint XInputGetBatteryInformation(uint user, byte deviceType, out BatteryInformation information);
}
