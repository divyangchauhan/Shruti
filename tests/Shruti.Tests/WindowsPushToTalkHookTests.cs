using System.Reflection;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using Shruti.Platform.Windows;
using Xunit;

namespace Shruti.Tests;

public sealed class WindowsPushToTalkHookTests
{
    private static readonly WindowsHotkey HoldChord = new(10, 0, "Ctrl+Win");

    [Fact]
    public void LostModifierOnlyHook_RecoversWithoutSettingsChangeOrCallerMessagePump()
    {
        using var hook = new WindowsPushToTalkHook();
        hook.Configure(true, HoldChord);
        IntPtr original = Handle(hook);
        // Simulate Windows removing the native hook without notifying its owner.
        Assert.True(UnhookWindowsHookEx(original));

        Assert.True(SpinWait.SpinUntil(() => Handle(hook) != original, TimeSpan.FromSeconds(5)),
            "The enabled Ctrl+Win hook was not automatically replaced after native hook loss.");
        Assert.True(UnhookWindowsHookEx(Handle(hook)), "The replacement must be a live native hook.");
    }

    [Fact]
    public void ReapplyingSameChord_ReplacesLostNativeHook()
    {
        using var hook = new WindowsPushToTalkHook();
        hook.Configure(true, HoldChord);
        Assert.True(UnhookWindowsHookEx(Handle(hook)));

        hook.Configure(true, HoldChord);

        Assert.True(UnhookWindowsHookEx(Handle(hook)), "Reapplying an enabled shortcut must restore its hook.");
    }

    [Fact]
    public void DisabledHook_StaysDisabledDuringRecoveryInterval()
    {
        using var hook = new WindowsPushToTalkHook();
        hook.Configure(true, HoldChord);
        hook.Configure(false, null);

        Assert.False(SpinWait.SpinUntil(() => Handle(hook) != IntPtr.Zero, TimeSpan.FromSeconds(3)));
    }

    [Fact]
    public void Renewal_PreservesActiveModifierHoldAndBalancedRelease()
    {
        using var hook = new WindowsPushToTalkHook();
        hook.Configure(true, HoldChord);
        var transitions = new List<bool>();
        hook.KeyStateChanged += (_, e) => transitions.Add(e.IsPressed);
        WindowsModifierChord? chord = null;
        OnHookThread(hook, () =>
        {
            chord = Field<WindowsModifierChord>(hook, "_modifierChord");
            chord.Update(0xA2, true);
            chord.Update(0x5B, true);
            Call(hook, "RaiseKeyStateChanged", chord.IsPressed);
        });
        IntPtr original = Handle(hook);

        Assert.True(SpinWait.SpinUntil(() => Handle(hook) != original, TimeSpan.FromSeconds(5)));

        OnHookThread(hook, () =>
        {
            Assert.Same(chord, Field<WindowsModifierChord>(hook, "_modifierChord"));
            Assert.True(chord!.IsPressed);
            Assert.Equal(new[] { true }, transitions);
            Assert.True(chord.Update(0x5B, false));
            Assert.True(chord.IsPressed);
            Assert.False(chord.Update(0xA2, false));
            Call(hook, "RaiseKeyStateChanged", chord.IsPressed);
            Assert.Equal(new[] { true, false }, transitions);
        });
    }

    [Theory]
    [InlineData("suspend")]
    [InlineData("resume")]
    [InlineData("lock")]
    [InlineData("unlock")]
    public void SessionTransition_ReleasesStuckHoldAndRestoresLostHook(string transition)
    {
        using var hook = new WindowsPushToTalkHook();
        hook.Configure(true, HoldChord);
        using var released = new ManualResetEventSlim();
        hook.KeyStateChanged += (_, e) => { if (!e.IsPressed) released.Set(); };
        OnHookThread(hook, () =>
        {
            var chord = Field<WindowsModifierChord>(hook, "_modifierChord");
            chord.Update(0x5B, true);
            chord.Update(0xA2, true);
            Call(hook, "RaiseKeyStateChanged", true);
        });
        Assert.True(UnhookWindowsHookEx(Handle(hook)));

        NotifySessionTransition(hook, transition);

        Assert.True(released.Wait(TimeSpan.FromSeconds(2)), "The session event must release a hold whose key-up was lost.");
        OnHookThread(hook, () =>
        {
            var chord = Field<WindowsModifierChord>(hook, "_modifierChord");
            Assert.False(chord.IsPressed);
            Assert.False(chord.Update(0xA2, true));
            Assert.True(chord.Update(0x5B, true));
            Assert.True(chord.IsPressed);
            Assert.True(UnhookWindowsHookEx(Handle(hook)));
        });
    }

    [Fact]
    public void WakeDoesNotEnableDisabledShortcut_AndDisposeStopsRecovery()
    {
        var hook = new WindowsPushToTalkHook();
        try
        {
            hook.Configure(true, HoldChord);
            hook.Configure(false, null);
            NotifySessionTransition(hook, "resume");
            OnHookThread(hook, () => Assert.Equal(IntPtr.Zero, Handle(hook)));
            hook.Configure(true, HoldChord);
            hook.Dispose();
            NotifySessionTransition(hook, "unlock");
            Assert.Equal(IntPtr.Zero, Handle(hook));
            Assert.Throws<ObjectDisposedException>(() => hook.Configure(true, HoldChord));
        }
        finally
        {
            hook.Dispose();
        }
    }

    [Fact]
    public void NonModifierShortcut_ReleasePollingRunsWithoutCallerMessagePump()
    {
        using var hook = new WindowsPushToTalkHook();
        var key = new WindowsHotkey(0, 0x87, "F24");
        hook.Configure(true, key);
        using var released = new ManualResetEventSlim();
        hook.KeyStateChanged += (_, e) => { if (!e.IsPressed) released.Set(); };
        OnHookThread(hook, () =>
        {
            Call(hook, "RaiseKeyStateChanged", true);
            Call(hook, "QueueReleaseWhenHotkeyKeysAreUp", key);
        });

        Assert.True(released.Wait(TimeSpan.FromSeconds(2)), "Key-up polling must run on the hook thread.");
    }

    private static void NotifySessionTransition(WindowsPushToTalkHook hook, string transition)
    {
        object thread = Field<object>(hook, "_thread");
        if (transition is "resume" or "suspend")
            Call(thread, "PowerModeChanged", hook, new PowerModeChangedEventArgs(
                transition == "resume" ? PowerModes.Resume : PowerModes.Suspend));
        else
            Call(thread, "SessionSwitch", hook, new SessionSwitchEventArgs(
                transition == "unlock" ? SessionSwitchReason.SessionUnlock : SessionSwitchReason.SessionLock));
    }

    private static void OnHookThread(WindowsPushToTalkHook hook, Action action) =>
        Call(Field<object>(hook, "_thread"), "Invoke", action);

    private static object? Call(object target, string method, params object[] arguments) =>
        target.GetType().GetMethod(method, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)!
            .Invoke(target, arguments);

    private static T Field<T>(object target, string name) =>
        (T)target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target)!;

    private static IntPtr Handle(WindowsPushToTalkHook hook) =>
        Field<IntPtr>(hook, "_hookHandle");

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool UnhookWindowsHookEx(IntPtr hook);
}
