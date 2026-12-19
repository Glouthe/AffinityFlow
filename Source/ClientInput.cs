using System.Drawing;
using System.Runtime.InteropServices;

namespace AffinityFlow;

internal static class ClientInput
{
    internal const int Escape = 0x1B;
    internal const int Shift = 0x10;
    internal const int Control = 0x11;
    internal const int Alt = 0x12;
    private const ushort LeftControl = 0xA2;
    private const ushort LeftShift = 0xA0;
    private const uint KeyUp = 0x0002;
    private const uint ExtendedKey = 0x0001;
    private const uint LeftDown = 0x0002;
    private const uint LeftUp = 0x0004;
    private static readonly int InputSize = Marshal.SizeOf<Input>();

    internal static bool IsDown(int key) => (GetAsyncKeyState(key) & 0x8000) != 0;
    internal static bool HasOtherInput() => IsDown(Shift) || IsDown(Control) || IsDown(Alt)
        || IsDown(0x01) || IsDown(0x02) || IsDown(0x04) || IsDown(0x5B) || IsDown(0x5C)
        || IsDown(0x09) || IsDown(0x21) || IsDown(0x22) || IsDown(0x25) || IsDown(0x27);

    internal static nint Foreground(uint pid)
    {
        nint window = GetForegroundWindow();
        return window != 0 && pid != 0 && GetWindowThreadProcessId(window, out uint owner) != 0 && owner == pid ? window : 0;
    }

    internal static bool OwnsPoint(nint window, Point point) =>
        window != 0 && GetAncestor(WindowFromPoint(point), 2) == window;

    internal static Point? CursorPosition() => GetCursorPos(out Point point) ? point : null;
    internal static bool Move(Point point) => SetCursorPos(point.X, point.Y);

    internal static bool StepTabs(nint window, int steps)
    {
        if (steps is 0 or < -32 or > 32 || window == 0 || GetForegroundWindow() != window || HasOtherInput()) return false;
        ushort key = steps > 0 ? (ushort)0x27 : (ushort)0x25;
        Input release = Key(key, ExtendedKey | KeyUp);
        var inputs = new Input[2 * Math.Abs(steps)];
        for (int i = 0; i < inputs.Length; i += 2)
        {
            inputs[i] = Key(key, ExtendedKey);
            inputs[i + 1] = release;
        }
        uint sent = SendInput((uint)inputs.Length, inputs, InputSize);
        if ((sent & 1) != 0) SendInput(1, [release], InputSize);
        return sent == inputs.Length;
    }

    internal static bool Click(nint window, Point point, bool transfer, bool bypassAffinity = false)
    {
        if (GetForegroundWindow() != window || !OwnsPoint(window, point) || CursorPosition() != point || HasOtherInput())
        {
            return false;
        }

        Input[] sequence = !transfer ? [Mouse(LeftDown), Mouse(LeftUp)] : bypassAffinity
            ? [Key(LeftControl, 0), Key(LeftShift, 0), Mouse(LeftDown), Mouse(LeftUp), Key(LeftShift, KeyUp), Key(LeftControl, KeyUp)]
            : [Key(LeftControl, 0), Mouse(LeftDown), Mouse(LeftUp), Key(LeftControl, KeyUp)];
        uint sent = SendInput((uint)sequence.Length, sequence, InputSize);
        if (sent > 0 && sent < sequence.Length)
        {
            Input[] release = !transfer ? [Mouse(LeftUp)] : bypassAffinity
                ? [Mouse(LeftUp), Key(LeftShift, KeyUp), Key(LeftControl, KeyUp)]
                : [Mouse(LeftUp), Key(LeftControl, KeyUp)];
            SendInput((uint)release.Length, release, InputSize);
        }
        return sent == sequence.Length;
    }

    private static Input Key(ushort key, uint flags) => new()
    {
        Type = 1,
        Data = new InputData { Keyboard = new KeyboardInput { VirtualKey = key, Flags = flags } }
    };

    private static Input Mouse(uint flags) => new()
    {
        Data = new InputData { Mouse = new MouseInput { Flags = flags } }
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)] public MouseInput Mouse;
        [FieldOffset(0)] public KeyboardInput Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseInput
    {
        public int X, Y;
        public uint Data, Flags, Time;
        public nuint ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyboardInput
    {
        public ushort VirtualKey, ScanCode;
        public uint Flags, Time;
        public nuint ExtraInfo;
    }

    [DllImport("user32.dll")] private static extern short GetAsyncKeyState(int key);
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint window, out uint processId);
    [DllImport("user32.dll")] private static extern nint WindowFromPoint(Point point);
    [DllImport("user32.dll")] private static extern nint GetAncestor(nint window, uint flags);
    [DllImport("user32.dll")] private static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")] private static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] private static extern uint SendInput(uint count, [In] Input[] inputs, int size);
}
