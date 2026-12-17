using System.Security.Cryptography;
using System.Text;
using Avalonia;

namespace SplitConnect.App;

internal static class Program
{
    private static Mutex? _singleInstanceMutex;
    private static EventWaitHandle? _activationEvent;
    private static CancellationTokenSource? _activationCts;
    private static Action? _onActivated;

    [STAThread]
    public static void Main(string[] args)
    {
        string scopeHash = ComputeLocationHash(AppContext.BaseDirectory);
        string mutexName = $"Local\\SplitConnect_SingleInstance_{scopeHash}";
        string eventName = $"Local\\SplitConnect_Activate_{scopeHash}";

        _singleInstanceMutex = new Mutex(initiallyOwned: true, name: mutexName, out bool createdNew);
        if (!createdNew)
        {
            // Beri tahu instance yang sedang berjalan untuk fokus + tampilkan in-app toast
            try
            {
                using var existingEvent = EventWaitHandle.OpenExisting(eventName);
                existingEvent.Set();
            }
            catch
            {
                // Abaikan jika event belum siap
            }

            _singleInstanceMutex.Dispose();
            return;
        }

        _activationEvent = new EventWaitHandle(false, EventResetMode.AutoReset, eventName);
        _activationCts = new CancellationTokenSource();
        StartActivationListener(_activationEvent, _activationCts.Token);

        try
        {
            BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        }
        finally
        {
            ReleaseSingleInstance();
        }
    }

    public static void RegisterActivationCallback(Action callback)
    {
        _onActivated = callback;
    }

    public static void ReleaseSingleInstance()
    {
        try
        {
            _activationCts?.Cancel();
            _activationEvent?.Set();
            _activationEvent?.Dispose();
            _activationEvent = null;
        }
        catch
        {
            // Abaikan error pembersihan event
        }

        try
        {
            _singleInstanceMutex?.ReleaseMutex();
        }
        catch
        {
            // Abaikan jika mutex sudah dilepas
        }

        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .LogToTrace();

    private static void StartActivationListener(EventWaitHandle waitHandle, CancellationToken ct)
    {
        var thread = new Thread(() =>
        {
            while (!ct.IsCancellationRequested)
            {
                try
                {
                    waitHandle.WaitOne();
                    if (ct.IsCancellationRequested)
                    {
                        break;
                    }
                    _onActivated?.Invoke();
                }
                catch
                {
                    break;
                }
            }
        })
        {
            IsBackground = true,
            Name = "SplitConnect-ActivationListener"
        };
        thread.Start();
    }

    private static string ComputeLocationHash(string baseDir)
    {
        string normalized = Path.GetFullPath(baseDir).TrimEnd('\\', '/').ToUpperInvariant();
        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(normalized));
        return Convert.ToHexString(hash)[..16];
    }
}
