using System.Collections.Concurrent;
using System.Text.Json;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.Extensions.Options;

namespace DenonRemote.Services;

/// <summary>
/// The live half of the HTTP API: one long response that says what changed as it
/// changes, so a tray icon or a home-automation hub does not have to keep asking.
///
/// It is server-sent events - plain text over an ordinary GET, which curl and every
/// such hub can read. Each event is a whole receiver, the same document
/// <c>GET /api/receivers/{receiver}</c> answers with: a listener needs no memory of
/// what came before, and a missed event costs nothing.
/// </summary>
public static class ApiEvents
{
    /// <summary>A volume drag is dozens of changes a second; one event at the end of each burst is plenty.</summary>
    private static readonly TimeSpan Settle = TimeSpan.FromMilliseconds(120);

    /// <summary>Proxies and idle-timeouts drop a silent connection, and a silent one cannot be told from a dead one.</summary>
    private static readonly TimeSpan KeepAlive = TimeSpan.FromSeconds(20);

    public static async Task StreamAsync(HttpContext http, DenonRegistry registry, SceneStore scenes, string? only)
    {
        var ct = http.RequestAborted;
        var json = http.RequestServices.GetRequiredService<IOptions<JsonOptions>>().Value.SerializerOptions;

        string? onlyId = null;
        if (!string.IsNullOrEmpty(only))
        {
            if (RemoteApi.Find(registry.Clients, only) is not { } wanted)
            {
                http.Response.StatusCode = StatusCodes.Status404NotFound;
                await http.Response.WriteAsJsonAsync(new ApiError($"no receiver '{only}'"), ct);
                return;
            }
            onlyId = wanted.Config.Id;
        }

        http.Response.Headers.ContentType = "text/event-stream";
        http.Response.Headers.CacheControl = "no-cache";
        http.Response.Headers["X-Accel-Buffering"] = "no";

        var wake = new SemaphoreSlim(0);
        var dirty = new ConcurrentDictionary<string, byte>();
        var registryChanged = 0;
        var following = new Dictionary<string, (DenonClient Client, IDisposable Watch)>();
        var sent = new Dictionary<string, string>();

        void Wake()
        {
            // One permit is enough: whoever is woken takes everything that is waiting.
            if (wake.CurrentCount == 0) wake.Release();
        }

        void OnState(DenonClient client)
        {
            dirty[client.Config.Id] = 0;
            Wake();
        }

        void OnRegistry()
        {
            Interlocked.Exchange(ref registryChanged, 1);
            Wake();
        }

        // Follows the receivers there are now; answers with the ids that went away.
        List<string> Follow()
        {
            var now = registry.Clients.Where(c => onlyId is null || c.Config.Id == onlyId)
                .ToDictionary(c => c.Config.Id);

            var gone = following.Keys.Where(id => !now.ContainsKey(id)).ToList();
            foreach (var id in gone)
            {
                following[id].Client.StateChanged -= OnState;
                following[id].Watch.Dispose();
                following.Remove(id);
                sent.Remove(id);
            }

            foreach (var (id, client) in now)
            {
                if (following.ContainsKey(id)) continue;
                client.StateChanged += OnState;
                following[id] = (client, client.WatchPlayback());
                dirty[id] = 0;
            }

            return gone;
        }

        registry.Changed += OnRegistry;
        try
        {
            Follow();
            // How long a browser waits before reconnecting, should the stream drop.
            await http.Response.WriteAsync("retry: 3000\n\n", ct);

            while (!ct.IsCancellationRequested)
            {
                if (dirty.IsEmpty && Volatile.Read(ref registryChanged) == 0
                    && !await wake.WaitAsync(KeepAlive, ct))
                {
                    await http.Response.WriteAsync(": still here\n\n", ct);
                    await http.Response.Body.FlushAsync(ct);
                    continue;
                }

                await Task.Delay(Settle, ct);
                while (wake.CurrentCount > 0) await wake.WaitAsync(0, ct);

                if (Interlocked.Exchange(ref registryChanged, 0) == 1)
                {
                    foreach (var id in Follow())
                        await http.Response.WriteAsync(Format("gone", JsonSerializer.Serialize(new ApiGone(id), json)), ct);
                }

                foreach (var id in dirty.Keys.ToList())
                {
                    dirty.TryRemove(id, out _);
                    if (!following.TryGetValue(id, out var entry)) continue;

                    var document = JsonSerializer.Serialize(RemoteApi.Describe(entry.Client, scenes), json);
                    // Plenty of changes are invisible here - a line in the protocol
                    // log, a setting the API does not carry.
                    if (sent.TryGetValue(id, out var before) && before == document) continue;

                    sent[id] = document;
                    await http.Response.WriteAsync(Format("receiver", document), ct);
                }

                await http.Response.Body.FlushAsync(ct);
            }
        }
        catch (OperationCanceledException)
        {
            // The listener hung up, which is how every one of these ends.
        }
        finally
        {
            registry.Changed -= OnRegistry;
            foreach (var (client, watch) in following.Values)
            {
                client.StateChanged -= OnState;
                watch.Dispose();
            }
        }
    }

    /// <summary>One event on the wire. The data must be a single line, which serialised JSON is.</summary>
    internal static string Format(string name, string data) => $"event: {name}\ndata: {data}\n\n";
}

/// <summary>Fetches a cover on a caller's behalf, and keeps the last few.</summary>
public static class Art
{
    public sealed record Picture(byte[] Bytes, string ContentType);

    private const int Limit = 8 * 1024 * 1024;
    private const int Kept = 8;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };
    private static readonly ConcurrentDictionary<string, Picture> Recent = new();

    public static async Task<Picture?> FetchAsync(string source, CancellationToken ct)
    {
        if (Recent.TryGetValue(source, out var kept)) return kept;

        try
        {
            using var response = await Http.GetAsync(source, HttpCompletionOption.ResponseHeadersRead, ct);
            if (!response.IsSuccessStatusCode) return null;
            if (response.Content.Headers.ContentLength > Limit) return null;

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            while ((read = await stream.ReadAsync(chunk, ct)) > 0)
            {
                if (buffer.Length + read > Limit) return null;
                buffer.Write(chunk, 0, read);
            }

            var bytes = buffer.ToArray();
            // A receiver with no cover answers 200 with an error page; only pass on
            // what really is a picture, whatever the header claims.
            if (Kind(bytes) is not { } type) return null;

            if (Recent.Count >= Kept) Recent.Clear();
            return Recent[source] = new Picture(bytes, type);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or IOException)
        {
            return null;
        }
    }

    /// <summary>The picture format, from the first bytes.</summary>
    internal static string? Kind(ReadOnlySpan<byte> bytes) => bytes switch
    {
        [0xFF, 0xD8, 0xFF, ..] => "image/jpeg",
        [0x89, 0x50, 0x4E, 0x47, ..] => "image/png",
        [0x47, 0x49, 0x46, 0x38, ..] => "image/gif",
        [0x52, 0x49, 0x46, 0x46, _, _, _, _, 0x57, 0x45, 0x42, 0x50, ..] => "image/webp",
        [0x42, 0x4D, ..] => "image/bmp",
        _ => null,
    };
}
