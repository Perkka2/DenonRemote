using System.Net.Http.Json;
using System.Text.Json;

namespace DenonRemote.Tray;

/// <summary>One event from the stream: its name and its one line of data.</summary>
public readonly record struct ServerEvent(string Name, string Data);

/// <summary>
/// Reads server-sent events a line at a time. An event is "event:" and "data:" lines
/// closed by a blank one; a line starting with a colon is a comment, which the app
/// sends to show the connection is alive.
/// </summary>
public sealed class EventReader
{
    private string _name = "message";
    private string? _data;

    /// <summary>Takes one line; answers with an event when that line completes one.</summary>
    public ServerEvent? Feed(string line)
    {
        if (line.Length == 0)
        {
            var done = _data is null ? (ServerEvent?)null : new ServerEvent(_name, _data);
            _name = "message";
            _data = null;
            return done;
        }

        if (line[0] == ':') return null;

        var colon = line.IndexOf(':');
        var field = colon < 0 ? line : line[..colon];
        var value = colon < 0 ? "" : line[(colon + 1)..];
        if (value.StartsWith(' ')) value = value[1..];

        if (field == "event") _name = value;
        else if (field == "data") _data = _data is null ? value : _data + "\n" + value;
        return null;
    }
}

/// <summary>The app, from the outside: its HTTP API at one address.</summary>
public sealed class RemoteClient : IDisposable
{
    /// <summary>The app says something every 20 seconds; this long without a word and the connection is dead.</summary>
    private static readonly TimeSpan Silence = TimeSpan.FromSeconds(50);

    private readonly HttpClient _http;
    private readonly HttpClient _stream;

    public RemoteClient(Uri address)
    {
        Address = address;
        _http = new HttpClient { BaseAddress = address, Timeout = TimeSpan.FromSeconds(10) };
        _stream = new HttpClient { BaseAddress = address, Timeout = Timeout.InfiniteTimeSpan };
    }

    public Uri Address { get; }

    /// <summary>Whether Denon Remote - and not something else on that port - answers here.</summary>
    public async Task<bool> ProbeAsync(CancellationToken ct)
    {
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(3));
            var info = await _http.GetFromJsonAsync("api", ApiJson.Default.ApiInfo, timeout.Token);
            return string.Equals(info?.Name, "Denon Remote", StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return false;
        }
    }

    public async Task<List<ApiReceiver>?> ReceiversAsync(CancellationToken ct)
    {
        try
        {
            return await _http.GetFromJsonAsync("api/receivers", ApiJson.Default.ListApiReceiver, ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>Sends a command. Null when the app took it, otherwise its reason in words.</summary>
    public async Task<string?> PostAsync(string path, CancellationToken ct)
    {
        try
        {
            using var response = await _http.PostAsync(path, null, ct);
            if (response.IsSuccessStatusCode) return null;

            var body = await response.Content.ReadAsStringAsync(ct);
            try { return JsonSerializer.Deserialize(body, ApiJson.Default.ApiError)?.Error ?? $"HTTP {(int)response.StatusCode}"; }
            catch (JsonException) { return $"HTTP {(int)response.StatusCode}"; }
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return "Denon Remote did not answer";
        }
    }

    public async Task<byte[]?> BytesAsync(string path, CancellationToken ct)
    {
        try
        {
            return await _http.GetByteArrayAsync(path.TrimStart('/'), ct);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>
    /// Listens to the event stream until it ends or goes quiet. Returns normally when
    /// the connection is lost, for the caller to decide when to try again.
    /// </summary>
    public async Task ListenAsync(Action connected, Action<ServerEvent> received, CancellationToken ct)
    {
        try
        {
            using var response = await _stream.GetAsync("api/events", HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return;

            await using var body = await response.Content.ReadAsStreamAsync(ct);
            using var lines = new StreamReader(body);
            var reader = new EventReader();
            connected();

            while (!ct.IsCancellationRequested)
            {
                using var quiet = CancellationTokenSource.CreateLinkedTokenSource(ct);
                quiet.CancelAfter(Silence);

                var line = await lines.ReadLineAsync(quiet.Token);
                if (line is null) return;
                if (reader.Feed(line) is { } e) received(e);
            }
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException)
        {
            ct.ThrowIfCancellationRequested();
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _stream.Dispose();
    }
}
