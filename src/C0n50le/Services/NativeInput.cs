using System.Runtime.InteropServices;

namespace C0n50le.Services;

/// <summary>Where the input message being handled right now comes from.</summary>
internal static class NativeInput
{
    private const int ImoInjected = 0x00000002;

    /// <summary>True when the key or click being handled was typed by a program (SendInput), not by a device.</summary>
    public static bool IsInjected()
    {
        try { return GetCurrentInputMessageSource(out var source) && source.OriginId == ImoInjected; }
        catch (Exception ex) when (ex is EntryPointNotFoundException or DllNotFoundException) { return false; }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct InputMessageSource
    {
        public int DeviceType;
        public int OriginId;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetCurrentInputMessageSource(out InputMessageSource source);
}
