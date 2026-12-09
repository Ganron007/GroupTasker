using System.IO.Pipes;
using System.Text;
using GroupTasker.Domain.Interfaces;
using GroupTasker.Domain.Logging;

namespace GroupTasker.Infrastructure.Shell;

/// <summary>
/// Coordinates the launcher flyout: at most one process listens on the named pipe;
/// further invocations send the group name to that listener instead of starting a
/// second flyout.
///
/// Wire format: <c>uint32 length</c> (little-endian) followed by <c>length</c> UTF-8 bytes.
/// Replaces the original line-delimited protocol which would truncate on any newline
/// in the group name.
/// </summary>
public sealed class SingleInstanceService : IAsyncDisposable, IDisposable
{
    // ORDER MATTERS: static initializers run in textual order. UserSuffix
    // must be initialized before PipeName reads it — previously PipeName
    // captured null and every user shared the "GroupTasker-Launcher-"
    // pipe, silently voiding the per-user isolation.
    private static readonly string UserSuffix =
        System.Security.Principal.WindowsIdentity.GetCurrent().User?.Value ?? "anon";

    private static readonly string PipeName = "GroupTasker-Launcher-" + UserSuffix;
    private const int MaxPayloadBytes = 4 * 1024;

    private readonly CancellationTokenSource _cts = new();
    private readonly ILogger _logger;
    private Task? _listenerTask;
    private readonly HashSet<Task> _clientHandlers = [];
    private readonly object _clientHandlersGate = new();

    public event Action<string>? OnShowGroup;

    public SingleInstanceService(ILogger? logger = null)
    {
        _logger = logger ?? NullLogger.Instance;
    }

    private static readonly TimeSpan ClientReadTimeout = TimeSpan.FromSeconds(3);

    public void Start()
    {
        // Idempotent: a second call must not spawn a competing listener
        // that overwrites _listenerTask (leaking the first loop).
        _listenerTask ??= Task.Run(() => ListenLoopAsync(_cts.Token));
    }

    private async Task ListenLoopAsync(CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    PipeName, PipeDirection.In,
                    maxNumberOfServerInstances: NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte, PipeOptions.Asynchronous);

                await server.WaitForConnectionAsync(ct).ConfigureAwait(false);

                // Handle each client concurrently: one stalled client must
                // not block the listener from accepting the next click.
                var connected = server;
                server = null;
                var handler = HandleClientAsync(connected, ct);
                lock (_clientHandlersGate) _clientHandlers.Add(handler);
                _ = handler.ContinueWith(
                    _ => { lock (_clientHandlersGate) _clientHandlers.Remove(handler); },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                break;
            }
            catch (Exception ex)
            {
                server?.Dispose();
                _logger.Error(ex, "Named pipe listener encountered an error");
                try { await Task.Delay(250, ct).ConfigureAwait(false); }
                catch (OperationCanceledException) { break; }
            }
        }
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken ct)
    {
        using (server)
        {
            try
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                timeoutCts.CancelAfter(ClientReadTimeout);
                var groupName = await ReadFramedStringAsync(server, timeoutCts.Token).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(groupName))
                {
                    try { OnShowGroup?.Invoke(groupName); }
                    catch (Exception ex) { _logger.Error(ex, "OnShowGroup handler threw"); }
                }
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested)
            {
                _logger.Warning("Named pipe client timed out mid-message");
            }
            catch (Exception ex)
            {
                _logger.Error(ex, "Named pipe client handling failed");
            }
        }
    }

    private static async Task<string?> ReadFramedStringAsync(Stream stream, CancellationToken ct)
    {
        try
        {
            // ReadExactlyAsync, not a single ReadAsync: stream reads are not
            // guaranteed to fill the buffer, so a fragmented 4-byte header
            // (1-3 bytes in the first read) previously dropped the message
            // and the pinned-shortcut click was silently lost.
            var header = new byte[4];
            await stream.ReadExactlyAsync(header.AsMemory(0, 4), ct).ConfigureAwait(false);

            var length = BitConverter.ToInt32(header, 0);
            if (length <= 0 || length > MaxPayloadBytes) return null;

            var buffer = new byte[length];
            await stream.ReadExactlyAsync(buffer.AsMemory(0, length), ct).ConfigureAwait(false);

            return Encoding.UTF8.GetString(buffer);
        }
        catch (EndOfStreamException)
        {
            // Client disconnected mid-message; nothing to show.
            return null;
        }
    }

    /// <summary>
    /// Try to deliver a "show group X" message to an already-running primary instance.
    /// Returns true if delivered (we should exit), false if no server responded (we
    /// should become the primary instance).
    /// </summary>
    public static bool TryActivate(string groupName, ILogger? logger = null, int connectTimeoutMs = 1000)
    {
        var log = logger ?? NullLogger.Instance;
        try
        {
            var payload = Encoding.UTF8.GetBytes(groupName);
            if (payload.Length > MaxPayloadBytes) return false;
            using var client = new NamedPipeClientStream(".", PipeName, PipeDirection.Out);
            client.Connect(connectTimeoutMs);
            var header = BitConverter.GetBytes(payload.Length);
            client.Write(header, 0, header.Length);
            client.Write(payload, 0, payload.Length);
            client.Flush();
            return true;
        }
        catch (Exception ex)
        {
            log.Error(ex, "Failed to activate running instance for group {GroupName}", groupName);
            return false;
        }
    }

    public async ValueTask DisposeAsync()
    {
        try { _cts.Cancel(); } catch { /* already disposed */ }
        if (_listenerTask is not null)
        {
            try { await _listenerTask.ConfigureAwait(false); }
            catch { /* the loop swallowed any meaningful error already */ }
        }

        // Also drain in-flight client handlers: a handler still holding a
        // pipe instance after dispose could accept (and drop) the next
        // server's connections — observed as cross-test interference.
        Task[] handlers;
        lock (_clientHandlersGate) handlers = _clientHandlers.ToArray();
        if (handlers.Length > 0)
        {
            try { await Task.WhenAll(handlers).WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); }
            catch { /* timeout/cancelled: streams dispose with their handlers */ }
        }

        _cts.Dispose();
    }

    public void Dispose() => DisposeAsync().AsTask().GetAwaiter().GetResult();
}
