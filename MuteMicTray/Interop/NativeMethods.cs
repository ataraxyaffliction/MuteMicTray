using System.Runtime.InteropServices;

namespace MuteMicTray.Interop;

internal static class NativeMethods
{
    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

    [DllImport("user32.dll", SetLastError = true)]
    public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

    [DllImport("ole32.dll")]
    public static extern int PropVariantClear(ref PropVariant propVariant);
}
