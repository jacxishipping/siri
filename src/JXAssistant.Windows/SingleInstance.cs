using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace JXAssistant.Windows;

public sealed class SingleInstance : IDisposable
{
    private readonly Mutex mutex;
    private readonly EventWaitHandle activation;
    private readonly bool ownsMutex;
    private RegisteredWaitHandle? registration;
    public bool IsPrimary => ownsMutex;

    public SingleInstance(string dataDirectory)
    {
        var identity = WindowsIdentity.GetCurrent().User?.Value ?? throw new InvalidOperationException("Windows user identity unavailable.");
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(dataDirectory.ToUpperInvariant())))[..20];
        var prefix = $@"Local\JXAssistant.{identity}.{hash}";
        mutex = new Mutex(false, prefix + ".Mutex");
        activation = new EventWaitHandle(false, EventResetMode.AutoReset, prefix + ".Activate");
        try { ownsMutex = mutex.WaitOne(0); }
        catch (AbandonedMutexException) { ownsMutex = true; }
        if (!ownsMutex) activation.Set();
    }

    public void Listen(Action activate)
    {
        if (!IsPrimary) throw new InvalidOperationException("Only the primary instance can listen.");
        registration = ThreadPool.RegisterWaitForSingleObject(activation, (_, _) => activate(), null, Timeout.Infinite, false);
    }

    public void Dispose()
    {
        registration?.Unregister(null);
        activation.Dispose();
        if (ownsMutex) mutex.ReleaseMutex();
        mutex.Dispose();
    }
}