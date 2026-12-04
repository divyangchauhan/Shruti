using System.Reflection;
using System.Runtime.ExceptionServices;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Shruti.Platform.Windows;

// Low-level hooks run on their installing thread. Keep that message pump independent
// of WinUI rendering, model discovery and other work on the application's UI thread.
internal sealed class WindowsKeyboardHookThread : IDisposable
{
    private readonly Thread _thread;
    private readonly TaskCompletionSource<Forms.Control> _ready = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Action _renew;
    private readonly Action _reset;
    private volatile bool _disposed;

    public WindowsKeyboardHookThread(Action renew, Action reset)
    {
        _renew = renew;
        _reset = reset;
        _thread = new Thread(Run) { IsBackground = true, Name = "Shruti keyboard hook" };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        _ready.Task.GetAwaiter().GetResult();
    }

    public void Invoke(Action action)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (Thread.CurrentThread == _thread)
        {
            action();
            return;
        }

        try
        {
            _ready.Task.GetAwaiter().GetResult().Invoke(action);
        }
        catch (TargetInvocationException ex) when (ex.InnerException is not null)
        {
            ExceptionDispatchInfo.Capture(ex.InnerException).Throw();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        Invoke(Forms.Application.ExitThread);
        _disposed = true;
        if (Thread.CurrentThread != _thread) _thread.Join();
    }

    private void Run()
    {
        try
        {
            using var control = new Forms.Control();
            _ = control.Handle;
            using var timer = new Forms.Timer { Interval = 2000 };
            timer.Tick += (_, _) => _renew();
            SystemEvents.PowerModeChanged += PowerModeChanged;
            SystemEvents.SessionSwitch += SessionSwitch;
            try
            {
                timer.Start();
                _ready.SetResult(control);
                Forms.Application.Run();
            }
            finally
            {
                SystemEvents.PowerModeChanged -= PowerModeChanged;
                SystemEvents.SessionSwitch -= SessionSwitch;
            }
        }
        catch (Exception ex) when (!_ready.Task.IsCompleted)
        {
            _ready.TrySetException(ex);
        }
    }

    private void PowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode is PowerModes.Suspend or PowerModes.Resume) PostReset();
    }

    private void SessionSwitch(object sender, SessionSwitchEventArgs e)
    {
        if (e.Reason is SessionSwitchReason.SessionLock or SessionSwitchReason.SessionUnlock
            or SessionSwitchReason.ConsoleConnect or SessionSwitchReason.RemoteConnect)
            PostReset();
    }

    private void PostReset()
    {
        // SystemEvents uses its own thread. Never wait on it during hook shutdown.
        if (_disposed || !_ready.Task.IsCompletedSuccessfully) return;
        try
        {
            _ready.Task.Result.BeginInvoke((Action)(() =>
            {
                if (!_disposed) _reset();
            }));
        }
        catch (InvalidOperationException)
        {
            // The message window can be destroyed while a session event is queued.
        }
    }
}
