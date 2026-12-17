namespace SplitConnect.Core.Models;

/// <summary>
/// Penghitung statistik runtime thread-safe untuk satu server proxy lokal.
/// </summary>
public sealed class ProxyRouteCounters
{
    private long _activeConnections;
    private long _totalConnections;
    private long _bytesSent;
    private long _bytesReceived;
    private string _lastTargetHost = string.Empty;

    public long ActiveConnections => Interlocked.Read(ref _activeConnections);
    public long TotalConnections => Interlocked.Read(ref _totalConnections);
    public long BytesSent => Interlocked.Read(ref _bytesSent);
    public long BytesReceived => Interlocked.Read(ref _bytesReceived);
    public string LastTargetHost => Volatile.Read(ref _lastTargetHost);

    public void OnConnectionOpened(string targetHost)
    {
        Interlocked.Increment(ref _activeConnections);
        Interlocked.Increment(ref _totalConnections);
        if (!string.IsNullOrWhiteSpace(targetHost))
        {
            Volatile.Write(ref _lastTargetHost, targetHost);
        }
    }

    public void OnConnectionClosed()
    {
        long updated = Interlocked.Decrement(ref _activeConnections);
        if (updated < 0)
        {
            Interlocked.Exchange(ref _activeConnections, 0);
        }
    }

    public void AddBytesSent(long count)
    {
        if (count > 0)
        {
            Interlocked.Add(ref _bytesSent, count);
        }
    }

    public void AddBytesReceived(long count)
    {
        if (count > 0)
        {
            Interlocked.Add(ref _bytesReceived, count);
        }
    }

    public void Reset()
    {
        Interlocked.Exchange(ref _activeConnections, 0);
        Interlocked.Exchange(ref _totalConnections, 0);
        Interlocked.Exchange(ref _bytesSent, 0);
        Interlocked.Exchange(ref _bytesReceived, 0);
        Volatile.Write(ref _lastTargetHost, string.Empty);
    }
}

/// <summary>
/// Snapshot ringan status runtime satu rule untuk dibaca oleh UI.
/// </summary>
public sealed record RouteRuntimeSnapshot
{
    public string RuleId { get; init; } = string.Empty;
    public bool IsRunning { get; init; }
    public int LocalPort { get; init; }
    public string BoundAdapterName { get; init; } = string.Empty;
    public string BoundIPv4 { get; init; } = string.Empty;
    public long ActiveConnections { get; init; }
    public long TotalConnections { get; init; }
    public long BytesSent { get; init; }
    public long BytesReceived { get; init; }
    public string LastTargetHost { get; init; } = string.Empty;
    public string LastError { get; init; } = string.Empty;
    public DateTimeOffset? StartedAtUtc { get; init; }
}
