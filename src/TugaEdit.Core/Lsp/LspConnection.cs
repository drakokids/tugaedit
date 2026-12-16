using System.Collections.Concurrent;
using System.Text;
using System.Text.Json.Nodes;

namespace TugaEdit.Core.Lsp;

/// <summary>An error answer from the server (or the connection closed while waiting).</summary>
public sealed class LspException(string message, int code = 0) : Exception(message)
{
    public int Code { get; } = code;
}

/// <summary>
/// JSON-RPC 2.0 over a pair of streams with LSP framing (<c>Content-Length: N\r\n\r\n</c> + UTF-8 JSON).
/// Requests from the server go to <see cref="RequestHandler"/>, notifications to <see cref="Notification"/>;
/// both are called on the reading thread.
/// </summary>
public sealed class LspConnection : IDisposable
{
    private readonly Stream _input;
    private readonly Stream _output;
    private readonly SemaphoreSlim _writeLock = new(1, 1);
    private readonly ConcurrentDictionary<long, TaskCompletionSource<JsonNode?>> _pending = new();
    private readonly CancellationTokenSource _closing = new();
    private long _nextId;
    private Task? _reader;

    public LspConnection(Stream input, Stream output)
    {
        _input = input;
        _output = output;
    }

    /// <summary>A notification from the server (method, params).</summary>
    public event Action<string, JsonNode?>? Notification;

    /// <summary>Answers requests from the server; return the result or throw <see cref="LspException"/>.</summary>
    public Func<string, JsonNode?, Task<JsonNode?>>? RequestHandler { get; set; }

    /// <summary>The input stream ended or broke: the server is gone.</summary>
    public event Action<Exception?>? Closed;

    public bool IsClosed { get; private set; }

    public void Start() => _reader ??= Task.Run(ReadLoopAsync);

    public async Task<JsonNode?> RequestAsync(string method, JsonNode? parameters, CancellationToken ct = default)
    {
        var id = Interlocked.Increment(ref _nextId);
        var answer = new TaskCompletionSource<JsonNode?>(TaskCreationOptions.RunContinuationsAsynchronously);
        _pending[id] = answer;
        if (IsClosed) Fail(id, new LspException("The language server is not running."));
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["method"] = method };
        if (parameters is not null) message["params"] = parameters;
        await using (ct.Register(() =>
                     {
                         if (!_pending.TryRemove(id, out var waiting)) return;
                         waiting.TrySetCanceled(ct);
                         _ = NotifyAsync("$/cancelRequest", new JsonObject { ["id"] = id });
                     }))
        {
            await WriteAsync(message);
            return await answer.Task;
        }
    }

    public Task NotifyAsync(string method, JsonNode? parameters)
    {
        var message = new JsonObject { ["jsonrpc"] = "2.0", ["method"] = method };
        if (parameters is not null) message["params"] = parameters;
        return WriteAsync(message);
    }

    private async Task WriteAsync(JsonNode message)
    {
        if (IsClosed) return;
        var body = Encoding.UTF8.GetBytes(message.ToJsonString());
        var header = Encoding.ASCII.GetBytes($"Content-Length: {body.Length}\r\n\r\n");
        await _writeLock.WaitAsync();
        try
        {
            await _output.WriteAsync(header);
            await _output.WriteAsync(body);
            await _output.FlushAsync();
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException)
        {
            Close(e);
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private async Task ReadLoopAsync()
    {
        Exception? error = null;
        try
        {
            while (!_closing.IsCancellationRequested)
            {
                var body = await ReadMessageAsync();
                if (body is null) break;
                JsonNode? message;
                try
                {
                    message = JsonNode.Parse(body);
                }
                catch (System.Text.Json.JsonException)
                {
                    continue; // not ours to fix; keep reading
                }
                if (message is JsonObject obj) Dispatch(obj);
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or OperationCanceledException)
        {
            error = e;
        }
        Close(error);
    }

    private void Dispatch(JsonObject message)
    {
        var method = (string?)message["method"];
        var id = message["id"];
        if (method is null)
        {
            // An answer to one of our requests.
            if (id is null || !long.TryParse(id.ToString(), out var number) || !_pending.TryRemove(number, out var waiting)) return;
            if (message["error"] is { } error)
                waiting.TrySetException(new LspException((string?)error["message"] ?? "error", (int?)error["code"] ?? 0));
            else
                waiting.TrySetResult(message["result"]?.DeepClone());
            return;
        }

        var parameters = message["params"]?.DeepClone();
        if (id is null)
        {
            try
            {
                Notification?.Invoke(method, parameters);
            }
            catch (Exception)
            {
                // a bad handler must not stop the connection
            }
            return;
        }
        var requestId = id.DeepClone();
        _ = AnswerAsync(requestId, method, parameters);
    }

    private async Task AnswerAsync(JsonNode requestId, string method, JsonNode? parameters)
    {
        var answer = new JsonObject { ["jsonrpc"] = "2.0", ["id"] = requestId };
        try
        {
            if (RequestHandler is null) throw new LspException("Method not found: " + method, -32601);
            answer["result"] = await RequestHandler(method, parameters);
        }
        catch (LspException e)
        {
            answer["error"] = new JsonObject { ["code"] = e.Code == 0 ? -32603 : e.Code, ["message"] = e.Message };
        }
        catch (Exception e)
        {
            answer["error"] = new JsonObject { ["code"] = -32603, ["message"] = e.Message };
        }
        if (!answer.ContainsKey("result") && !answer.ContainsKey("error")) answer["result"] = null;
        await WriteAsync(answer);
    }

    /// <summary>Reads one framed message; null at the end of the stream.</summary>
    private async Task<string?> ReadMessageAsync()
    {
        var length = -1;
        while (true)
        {
            var line = await ReadHeaderLineAsync();
            if (line is null) return null;
            if (line.Length == 0)
            {
                if (length >= 0) break;
                continue; // stray blank line
            }
            var colon = line.IndexOf(':');
            if (colon > 0 && line[..colon].Trim().Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                int.TryParse(line[(colon + 1)..].Trim(), out length);
        }
        var buffer = new byte[length];
        var read = 0;
        while (read < length)
        {
            var n = await _input.ReadAsync(buffer.AsMemory(read, length - read), _closing.Token);
            if (n == 0) return null;
            read += n;
        }
        return Encoding.UTF8.GetString(buffer);
    }

    private readonly byte[] _one = new byte[1];

    private async Task<string?> ReadHeaderLineAsync()
    {
        var bytes = new List<byte>(64);
        while (true)
        {
            var n = await _input.ReadAsync(_one, _closing.Token);
            if (n == 0) return null;
            if (_one[0] == '\n') break;
            if (_one[0] != '\r') bytes.Add(_one[0]);
            if (bytes.Count > 8192) throw new IOException("Header line too long.");
        }
        return Encoding.ASCII.GetString(bytes.ToArray());
    }

    private void Fail(long id, Exception error)
    {
        if (_pending.TryRemove(id, out var waiting)) waiting.TrySetException(error);
    }

    private void Close(Exception? error)
    {
        lock (_pending)
        {
            if (IsClosed) return;
            IsClosed = true;
        }
        foreach (var id in _pending.Keys.ToList()) Fail(id, new LspException("The language server stopped."));
        Closed?.Invoke(error);
    }

    public void Dispose()
    {
        _closing.Cancel();
        Close(null);
        try { _output.Dispose(); } catch (IOException) { }
        try { _input.Dispose(); } catch (IOException) { }
    }
}
