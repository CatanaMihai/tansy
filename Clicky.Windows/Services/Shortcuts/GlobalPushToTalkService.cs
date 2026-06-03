using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows;
using Clicky.Windows.Contracts;

namespace Clicky.Windows.Services.Shortcuts;

public sealed class GlobalPushToTalkService : IGlobalPushToTalkService, IDisposable
{
    private NativeMethods.LowLevelKeyboardProc? keyboardHookCallback;
    private IntPtr keyboardHookHandle = IntPtr.Zero;
    private bool isControlPressed;
    private bool isAltPressed;
    private bool isPushToTalkActive;

    public event EventHandler? PushToTalkPressed;
    public event EventHandler? PushToTalkReleased;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        if (keyboardHookHandle != IntPtr.Zero)
        {
            return Task.CompletedTask;
        }

        keyboardHookCallback = HandleKeyboardHookCallback;
        keyboardHookHandle = NativeMethods.SetHook(keyboardHookCallback);
        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        if (keyboardHookHandle != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(keyboardHookHandle);
            keyboardHookHandle = IntPtr.Zero;
        }

        isControlPressed = false;
        isAltPressed = false;
        isPushToTalkActive = false;
        return Task.CompletedTask;
    }

    public void Dispose()
    {
        _ = StopAsync(CancellationToken.None);
    }

    private IntPtr HandleKeyboardHookCallback(int code, IntPtr wParam, IntPtr lParam)
    {
        if (code < 0)
        {
            return NativeMethods.CallNextHookEx(keyboardHookHandle, code, wParam, lParam);
        }

        NativeMethods.KeyboardLowLevelHookStruct keyInfo = Marshal.PtrToStructure<NativeMethods.KeyboardLowLevelHookStruct>(lParam);
        int messageValue = wParam.ToInt32();

        bool isKeyDown = messageValue is NativeMethods.WmKeyDown or NativeMethods.WmSysKeyDown;
        bool isKeyUp = messageValue is NativeMethods.WmKeyUp or NativeMethods.WmSysKeyUp;

        if (keyInfo.VirtualKeyCode == NativeMethods.VirtualKeyControlLeft || keyInfo.VirtualKeyCode == NativeMethods.VirtualKeyControlRight)
        {
            isControlPressed = isKeyDown || (isControlPressed && !isKeyUp);
        }
        else if (keyInfo.VirtualKeyCode == NativeMethods.VirtualKeyMenuLeft || keyInfo.VirtualKeyCode == NativeMethods.VirtualKeyMenuRight)
        {
            isAltPressed = isKeyDown || (isAltPressed && !isKeyUp);
        }

        bool shouldBeActive = isControlPressed && isAltPressed;

        if (shouldBeActive && !isPushToTalkActive)
        {
            isPushToTalkActive = true;
            DispatchShortcutTransition(() => PushToTalkPressed?.Invoke(this, EventArgs.Empty));
        }
        else if (!shouldBeActive && isPushToTalkActive)
        {
            isPushToTalkActive = false;
            DispatchShortcutTransition(() => PushToTalkReleased?.Invoke(this, EventArgs.Empty));
        }

        return NativeMethods.CallNextHookEx(keyboardHookHandle, code, wParam, lParam);
    }

    private static void DispatchShortcutTransition(Action shortcutTransitionAction)
    {
        if (System.Windows.Application.Current?.Dispatcher is null)
        {
            Task.Run(shortcutTransitionAction);
            return;
        }

        System.Windows.Application.Current.Dispatcher.BeginInvoke(shortcutTransitionAction);
    }

    private static class NativeMethods
    {
        internal const int WhKeyboardLl = 13;
        internal const int WmKeyDown = 0x0100;
        internal const int WmKeyUp = 0x0101;
        internal const int WmSysKeyDown = 0x0104;
        internal const int WmSysKeyUp = 0x0105;

        internal const int VirtualKeyControlLeft = 0xA2;
        internal const int VirtualKeyControlRight = 0xA3;
        internal const int VirtualKeyMenuLeft = 0xA4;
        internal const int VirtualKeyMenuRight = 0xA5;

        internal delegate IntPtr LowLevelKeyboardProc(int code, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        internal struct KeyboardLowLevelHookStruct
        {
            public uint VirtualKeyCode;
            public uint ScanCode;
            public uint Flags;
            public uint Time;
            public nuint ExtraInfo;
        }

        internal static IntPtr SetHook(LowLevelKeyboardProc lowLevelKeyboardProc)
        {
            using Process currentProcess = Process.GetCurrentProcess();
            using ProcessModule currentProcessModule = currentProcess.MainModule!;

            return SetWindowsHookEx(
                WhKeyboardLl,
                lowLevelKeyboardProc,
                GetModuleHandle(currentProcessModule.ModuleName),
                0);
        }

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        internal static extern IntPtr SetWindowsHookEx(int idHook, LowLevelKeyboardProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        internal static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        internal static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        internal static extern IntPtr GetModuleHandle(string? lpModuleName);
    }
}
