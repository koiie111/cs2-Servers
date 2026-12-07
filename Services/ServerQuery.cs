using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Servers.Services;

public class ServerQuery(int timeoutMs, int cacheTtlSeconds)
{
    private readonly int _timeoutMs = Math.Max(200, timeoutMs);
    private readonly TimeSpan _ttl = TimeSpan.FromSeconds(Math.Max(0, cacheTtlSeconds));
    private readonly object _gate = new();
    private readonly Dictionary<(string Address, int Port), (long Timestamp, QueryResult Result)> _cache = new();
    private readonly Dictionary<(string Address, int Port), Task<QueryResult>> _pending = new();
    private readonly SemaphoreSlim _connections = new(16);

    public Task<QueryResult> QueryAsync(string address, int port, CancellationToken token)
    {
        var key = (address, port);
        TaskCompletionSource<QueryResult> completion;
        lock (_gate)
        {
            if (_ttl > TimeSpan.Zero && _cache.TryGetValue(key, out var cached)
                && System.Diagnostics.Stopwatch.GetElapsedTime(cached.Timestamp) <= _ttl)
                return Task.FromResult(cached.Result);
            if (_pending.TryGetValue(key, out var pending))
                return pending;

            completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
            _pending.Add(key, completion.Task);
        }

        _ = CompleteQueryAsync(key, completion, token);
        return completion.Task;
    }

    private async Task CompleteQueryAsync((string Address, int Port) key,
        TaskCompletionSource<QueryResult> completion, CancellationToken token)
    {
        try
        {
            await _connections.WaitAsync(token).ConfigureAwait(false);
            QueryResult result;
            try { result = await QueryA2SInfo(key.Address, key.Port, token).ConfigureAwait(false); }
            finally { _connections.Release(); }
            lock (_gate)
            {
                if (_ttl > TimeSpan.Zero && !token.IsCancellationRequested)
                    _cache[key] = (System.Diagnostics.Stopwatch.GetTimestamp(), result);
                _pending.Remove(key);
            }
            completion.SetResult(result);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            lock (_gate) _pending.Remove(key);
            completion.SetCanceled(token);
        }
        catch (Exception ex)
        {
            lock (_gate) _pending.Remove(key);
            completion.SetException(ex);
        }
    }

    public sealed record QueryResult(bool Ok = false, string Map = "unknown", int Players = 0, int MaxPlayers = 0, int Bots = 0)
    {
        internal int HumanPlayers => Ok ? Math.Max(0, Players - Bots) : 0;
    }

    private static readonly QueryResult Offline = new();
    private static readonly byte[] InfoRequest = [0xff, 0xff, 0xff, 0xff, 0x54, .. "Source Engine Query\0"u8];

    private async Task<IPEndPoint> BuildEndpoint(string address, int port, CancellationToken token)
    {
        if (IPAddress.TryParse(address, out var ip)) return new IPEndPoint(ip, port);

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_timeoutMs);
        var addresses = await Dns.GetHostAddressesAsync(address, deadline.Token).ConfigureAwait(false);
        var preferred = addresses.FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork)
            ?? addresses.FirstOrDefault()
            ?? throw new SocketException((int)SocketError.HostNotFound);
        return new IPEndPoint(preferred, port);
    }

    private async Task<QueryResult> QueryA2SInfo(string address, int port, CancellationToken token)
    {
        try
        {
            var endpoint = await BuildEndpoint(address, port, token).ConfigureAwait(false);
            using var udp = new UdpClient(endpoint.AddressFamily);
            udp.Connect(endpoint);

            await udp.SendAsync(InfoRequest.AsMemory(), token).ConfigureAwait(false);
            var data = await ReceiveAsync(udp, token).ConfigureAwait(false);
            if (!HasHeader(data)) return Offline;

            if (data[4] == 0x41)
            {
                if (data.Length < 9) return Offline;
                var challenged = new byte[InfoRequest.Length + 4];
                InfoRequest.CopyTo(challenged, 0);
                data.AsSpan(5, 4).CopyTo(challenged.AsSpan(InfoRequest.Length));
                await udp.SendAsync(challenged.AsMemory(), token).ConfigureAwait(false);
                data = await ReceiveAsync(udp, token).ConfigureAwait(false);
                if (!HasHeader(data)) return Offline;
            }

            return data[4] == 0x49 ? ParseInfo(data) : Offline;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Offline;
        }
        catch (SocketException)
        {
            return Offline;
        }
        catch (ArgumentException)
        {
            return Offline;
        }
    }

    private async Task<byte[]> ReceiveAsync(UdpClient udp, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_timeoutMs);
        return (await udp.ReceiveAsync(deadline.Token).ConfigureAwait(false)).Buffer;
    }

    private static bool HasHeader(ReadOnlySpan<byte> data) =>
        data.Length >= 5 && data[..4].SequenceEqual(InfoRequest.AsSpan(0, 4));

    private static QueryResult ParseInfo(ReadOnlySpan<byte> data)
    {
        // Skip the protocol byte, then read the name, map, folder, and game strings.
        if (data.Length < 6) return Offline;
        data = data[6..];
        var map = "unknown";
        for (var field = 0; field < 4; field++)
        {
            var terminator = data.IndexOf((byte)0);
            if (terminator < 0) return Offline;
            if (field == 1) map = Encoding.UTF8.GetString(data[..terminator]);
            data = data[(terminator + 1)..];
        }

        // Two application-ID bytes precede players, max players, and bots.
        if (data.Length < 5) return Offline;
        return new QueryResult(true, string.IsNullOrWhiteSpace(map) ? "unknown" : map, data[2], data[3], data[4]);
    }
}
