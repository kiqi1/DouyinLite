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
    private Task? _listenerTask;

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

        _listenerTask = Task.Run(() =>
        {
            var handles = new WaitHandle[] { _wakeEvent, token.WaitHandle };
            while (!token.IsCancellationRequested)
            {
                try
                {
                    var idx = WaitHandle.WaitAny(handles);
                    if (idx != 0) break;
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (MainWindow is MainWindow mw)
                            mw.BringToFrontAndWake();
                    });
                }
                catch (ObjectDisposedException)
                {
                    break;
                }
            }
        }, token);

        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _listenerCts?.Cancel();
            _listenerTask?.Wait(TimeSpan.FromMilliseconds(300));
            _listenerCts?.Dispose();
            _wakeEvent?.Dispose();
            if (_instanceMutex != null)
            {
                try { _instanceMutex.ReleaseMutex(); } catch (ApplicationException) { }
                _instanceMutex.Dispose();
            }
        }
        catch { }
        base.OnExit(e);
    }
}
