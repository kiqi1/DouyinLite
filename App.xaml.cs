using System.Threading;
using System.Windows;

namespace DouyinLite;

public partial class App : Application
{
    private const string MutexName = @"Local\DouyinLite_SingleInstance_Mutex";
    private const string WakeEventName = @"Local\DouyinLite_WakeExisting_Event";

    private Mutex? _instanceMutex;
    private EventWaitHandle? _wakeEvent;
    private CancellationTokenSource? _listenerCts;

    protected override void OnStartup(StartupEventArgs e)
    {
        _instanceMutex = new Mutex(true, MutexName, out var createdNew);
        if (!createdNew)
        {
            // Signal the already-running instance to restore & come to foreground, then exit cleanly
            try
            {
                using var wake = EventWaitHandle.OpenExisting(WakeEventName);
                wake.Set();
            }
            catch { }
            Shutdown();
            return;
        }

        _wakeEvent = new EventWaitHandle(false, EventResetMode.AutoReset, WakeEventName);
        _listenerCts = new CancellationTokenSource();
        var token = _listenerCts.Token;

        _ = Task.Run(() =>
        {
            var handles = new WaitHandle[] { _wakeEvent, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                var idx = WaitHandle.WaitAny(handles);
                if (idx != 0) break;
                Dispatcher.BeginInvoke(() =>
                {
                    if (MainWindow is MainWindow mw)
                        mw.BringToFrontAndWake();
                });
            }
        }, token);

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _listenerCts?.Cancel();
            _listenerCts?.Dispose();
            _wakeEvent?.Dispose();
            _instanceMutex?.ReleaseMutex();
            _instanceMutex?.Dispose();
        }
        catch { }
        base.OnExit(e);
    }
}
