using System.Runtime.InteropServices;

namespace Tansy.Windows.Services.Desktop;

// Presses keys by name, such as ["ctrl", "end"] or ["win", "d"]. SendKeys has no Windows key, and
// types a name it does not know as text: "win", "d" used to write "wind" into the open document.
internal static class KeyboardInput
{
    private static readonly Dictionary<string, ushort> Modifiers = new()
    {
        ["ctrl"] = 0x11, ["control"] = 0x11, ["shift"] = 0x10, ["alt"] = 0x12,
        ["win"] = 0x5B, ["windows"] = 0x5B, ["meta"] = 0x5B, ["super"] = 0x5B
    };

    private static readonly Dictionary<string, ushort> NamedKeys = new()
    {
        ["enter"] = 0x0D, ["return"] = 0x0D, ["tab"] = 0x09, ["esc"] = 0x1B, ["escape"] = 0x1B,
        ["space"] = 0x20, [" "] = 0x20, ["backspace"] = 0x08, ["delete"] = 0x2E, ["del"] = 0x2E, ["insert"] = 0x2D,
        ["pageup"] = 0x21, ["pgup"] = 0x21, ["pagedown"] = 0x22, ["pgdn"] = 0x22, ["end"] = 0x23, ["home"] = 0x24,
        ["left"] = 0x25, ["up"] = 0x26, ["right"] = 0x27, ["down"] = 0x28,
        ["arrowleft"] = 0x25, ["arrowup"] = 0x26, ["arrowright"] = 0x27, ["arrowdown"] = 0x28,
        ["printscreen"] = 0x2C, ["capslock"] = 0x14, ["plus"] = 0xBB, ["minus"] = 0xBD
    };

    // Without this flag, some of these keys act as the number pad.
    private static readonly HashSet<ushort> ExtendedKeys =
        [0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B];

    // Modifiers are held for the next key only, so several shortcuts can follow each other.
    // Presses nothing and returns false when a key is unknown.
    public static bool TryPress(params string[] keys)
    {
        List<Input> inputs = [];
        List<ushort> heldModifiers = [];

        foreach (string key in keys.SelectMany(SplitShortcut))
        {
            if (Modifiers.TryGetValue(key, out ushort modifier))
            {
                heldModifiers.Add(modifier);
                inputs.Add(CreateInput(modifier, isUp: false));
                continue;
            }

            if (FindKey(key) is not { } virtualKey)
            {
                return false;
            }

            if (virtualKey.NeedsShift && !heldModifiers.Contains(Modifiers["shift"]))
            {
                heldModifiers.Add(Modifiers["shift"]);
                inputs.Add(CreateInput(Modifiers["shift"], isUp: false));
            }

            inputs.Add(CreateInput(virtualKey.Code, isUp: false));
            inputs.Add(CreateInput(virtualKey.Code, isUp: true));
            ReleaseModifiers(heldModifiers, inputs);
        }

        ReleaseModifiers(heldModifiers, inputs);
        return inputs.Count > 0 && SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<Input>()) == inputs.Count;
    }

    public static bool UsesWindowsKey(IEnumerable<string> keys) =>
        keys.SelectMany(SplitShortcut).Any(key => Modifiers.TryGetValue(key, out ushort modifier) && modifier == Modifiers["win"]);

    // Planners also write a shortcut as one text, such as "ctrl+s" or "Page Down".
    private static IEnumerable<string> SplitShortcut(string key)
    {
        string lowered = key.ToLowerInvariant();
        return lowered.Length > 1 && lowered.Contains('+')
            ? lowered.Split('+', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(CleanName)
            : [CleanName(lowered)];
    }

    private static string CleanName(string key) =>
        key.Length > 1 ? key.Replace(" ", "").Replace("_", "").Replace("-", "") : key;

    private static (ushort Code, bool NeedsShift)? FindKey(string key)
    {
        if (NamedKeys.TryGetValue(key, out ushort namedKey))
        {
            return (namedKey, false);
        }

        if (key.Length is 2 or 3 && key[0] == 'f' && int.TryParse(key[1..], out int number) && number is >= 1 and <= 24)
        {
            return ((ushort)(0x70 + number - 1), false);
        }

        short scan = key.Length == 1 ? VkKeyScan(key[0]) : (short)-1;
        return scan == -1 ? null : ((ushort)(scan & 0xFF), (scan & 0x100) != 0);
    }

    private static void ReleaseModifiers(List<ushort> heldModifiers, List<Input> inputs)
    {
        inputs.AddRange(Enumerable.Reverse(heldModifiers).Select(modifier => CreateInput(modifier, isUp: true)));
        heldModifiers.Clear();
    }

    private static Input CreateInput(ushort virtualKey, bool isUp) => new()
    {
        Type = KeyboardInputType,
        Data = new InputData
        {
            Keyboard = new KeyData
            {
                VirtualKey = virtualKey,
                Flags = (isUp ? KeyUp : 0) | (ExtendedKeys.Contains(virtualKey) ? ExtendedKey : 0)
            }
        }
    };

    private const uint KeyboardInputType = 1;
    private const uint ExtendedKey = 0x0001;
    private const uint KeyUp = 0x0002;

    [StructLayout(LayoutKind.Sequential)]
    private struct Input
    {
        public uint Type;
        public InputData Data;
    }

    // Windows checks the size, which the larger mouse data sets.
    [StructLayout(LayoutKind.Explicit)]
    private struct InputData
    {
        [FieldOffset(0)]
        public MouseData Mouse;

        [FieldOffset(0)]
        public KeyData Keyboard;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MouseData
    {
        public int X;
        public int Y;
        public uint Data;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct KeyData
    {
        public ushort VirtualKey;
        public ushort ScanCode;
        public uint Flags;
        public uint Time;
        public UIntPtr ExtraInfo;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, Input[] inputs, int size);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern short VkKeyScan(char character);
}
