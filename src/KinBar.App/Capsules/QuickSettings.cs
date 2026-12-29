using System.Runtime.InteropServices;

namespace KinBar.App.Capsules;

internal static class QuickSettings
{
    // INPUT has a DWORD type followed by a pointer-aligned union sized for MOUSEINPUT.
    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public Payload Data;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MousePayload
    {
        public uint X, Y, Data, Flags, Time;
        public nuint Extra;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct Payload
    {
        [FieldOffset(0)] public ushort Key;
        [FieldOffset(4)] public uint Flags;
        [FieldOffset(0)] public MousePayload Mouse;
        [FieldOffset(0)] public nint Alignment;
    }

    [DllImport("user32.dll")]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    public static bool Open() => OpenPanel(0x41);
    public static bool OpenNotifications() => OpenPanel(0x4E);
    public static bool ToggleDesktop() => OpenPanel(0x44);

    private static bool OpenPanel(ushort key)
    {
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.None) return false;
        static Input Key(ushort code, bool up) => new()
        {
            Type = 1, Data = new Payload { Key = code, Flags = (up ? 2u : 0) | (code == 0x5B ? 1u : 0) }
        };
        return SendInput(4, [Key(0x5B, false), Key(key, false), Key(key, true), Key(0x5B, true)],
            Marshal.SizeOf<Input>()) == 4;
    }
}
