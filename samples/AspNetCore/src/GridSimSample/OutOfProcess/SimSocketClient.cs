using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace GridSimSample.OutOfProcess;

/// <summary>
/// A client of the GridSim web host's streaming socket, <c>/ws/sim</c>. Control frames go up as JSON text
/// (<c>{"action":"start","case":"case9"}</c>, then <c>play</c>, <c>pause</c>, <c>step</c>, <c>seek</c>, <c>speed</c>,
/// <c>trip</c>); the host answers with one <c>topology</c> frame, then a <c>state</c> frame per tick, and an
/// <c>error</c> frame for anything it cannot act on.
/// </summary>
public sealed class SimSocketClient : IAsyncDisposable
{
    private readonly ClientWebSocket _socket = new();

    /// <summary>Connect to <paramref name="uri"/> (for example <c>ws://127.0.0.1:5540/ws/sim</c>).</summary>
    public async Task ConnectAsync(Uri uri, CancellationToken ct) => await _socket.ConnectAsync(uri, ct).ConfigureAwait(false);

    /// <summary>Send one control frame.</summary>
    public async Task SendAsync(JsonObject control, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(control);
        byte[] bytes = Encoding.UTF8.GetBytes(control.ToJsonString());
        await _socket.SendAsync(bytes, WebSocketMessageType.Text, endOfMessage: true, ct).ConfigureAwait(false);
    }

    /// <summary>Read the next whole frame (fragments assembled) as JSON; null when the host closed the socket.</summary>
    public async Task<JsonDocument?> ReceiveAsync(CancellationToken ct)
    {
        using var message = new MemoryStream();
        byte[] buffer = new byte[64 * 1024];
        while (true)
        {
            WebSocketReceiveResult r = await _socket.ReceiveAsync(buffer, ct).ConfigureAwait(false);
            if (r.MessageType == WebSocketMessageType.Close) return null;
            message.Write(buffer, 0, r.Count);
            if (r.EndOfMessage) break;
        }
        message.Position = 0;
        return await JsonDocument.ParseAsync(message, cancellationToken: ct).ConfigureAwait(false);
    }

    /// <summary>Read frames until one of <paramref name="type"/> arrives (other frames are skipped), or the socket closes.</summary>
    public async Task<JsonDocument?> ReceiveTypeAsync(string type, CancellationToken ct)
    {
        while (await ReceiveAsync(ct).ConfigureAwait(false) is { } frame)
        {
            if (frame.RootElement.TryGetProperty("type", out JsonElement t) && t.GetString() == type) return frame;
            frame.Dispose();
        }
        return null;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        if (_socket.State == WebSocketState.Open)
        {
            using var done = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            try { await _socket.CloseAsync(WebSocketCloseStatus.NormalClosure, "done", done.Token).ConfigureAwait(false); }
            catch (Exception ex) when (ex is WebSocketException or OperationCanceledException) { }
        }
        _socket.Dispose();
    }
}
