using System.Diagnostics;
using System.Text.Json;

namespace DenonRemote.Tray;

/// <summary>
/// What the tray remembers, in tray.json beside the app's own settings. Whether it
/// starts at login is not in here: the operating system holds that, and is asked.
/// </summary>
public sealed class TraySettings
{
    public const string LocalAddress = "http://localhost:5080";

    /// <summary>Where Denon Remote is. On this machine, the tray starts it when needed.</summary>
    public string Address { get; set; } = LocalAddress;

    /// <summary>The receiver the menu showed last.</summary>
    public string? Receiver { get; set; }

    /// <summary>The same folder the app uses: $DENONREMOTE_DATA, or ~/.denonremote.</summary>
    public static string Folder =>
        Environment.GetEnvironmentVariable("DENONREMOTE_DATA") is { Length: > 0 } named
            ? named
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".denonremote");

    private static string File => Path.Combine(Folder, "tray.json");

    public static TraySettings Load()
    {
        try
        {
            return JsonSerializer.Deserialize(System.IO.File.ReadAllText(File), ApiJson.Default.TraySettings) ?? new();
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return new();
        }
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllText(File, JsonSerializer.Serialize(this, ApiJson.Default.TraySettings));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Not worth stopping for: the tray works, it just forgets.
        }
    }

    /// <summary>
    /// An address as someone would type it - "10.0.1.5:5080", "nas.local", a full
    /// URL - as the address of the app. Null when it cannot be one. Nothing typed
    /// means this machine.
    /// </summary>
    public static Uri? Parse(string? typed)
    {
        var text = typed?.Trim() ?? "";
        if (text.Length == 0) text = LocalAddress;
        if (!text.Contains("://")) text = "http://" + text;

        if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)) return null;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) return null;
        if (uri.Host.Length == 0) return null;

        // "10.0.1.5" alone means the app's own port, not port 80.
        var port = text.Contains(":" + uri.Port, StringComparison.Ordinal) || uri.Scheme == Uri.UriSchemeHttps
            ? uri.Port
            : 5080;
        return new UriBuilder(uri.Scheme, uri.Host, port).Uri;
    }
}

/// <summary>
/// A copy of the app started by the tray, for when there is none on this machine.
/// One that was already running is left alone, on the way in and on the way out.
/// </summary>
public sealed class LocalServer : IDisposable
{
    private Process? _owned;

    public bool Owned => _owned is { HasExited: false };

    /// <summary>
    /// Makes sure the app answers at <paramref name="client"/>'s address. Null when it
    /// does, otherwise why not.
    /// </summary>
    public async Task<string?> EnsureAsync(RemoteClient client, string? executable, CancellationToken ct)
    {
        if (await client.ProbeAsync(ct)) return null;
        if (Owned) return "Denon Remote was started but is not answering";

        if (executable is null || !File.Exists(executable))
            return "Denon Remote is not running, and its program was not found beside this one";

        try
        {
            _owned = Process.Start(new ProcessStartInfo(executable)
            {
                ArgumentList = { "--no-browser", "--port", client.Address.Port.ToString() },
                WorkingDirectory = Path.GetDirectoryName(executable)!,
                UseShellExecute = false,
                CreateNoWindow = true,
            });
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            return "Denon Remote could not be started: " + ex.Message;
        }

        for (var i = 0; i < 40; i++)
        {
            await Task.Delay(500, ct);
            if (await client.ProbeAsync(ct)) return null;
            if (_owned is null or { HasExited: true }) return "Denon Remote stopped as soon as it was started";
        }

        return "Denon Remote was started but is not answering";
    }

    /// <summary>Stops the copy this tray started, if it did.</summary>
    public void Stop()
    {
        try
        {
            if (Owned) _owned!.Kill(entireProcessTree: true);
        }
        catch (Exception ex) when (ex is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            // Already gone.
        }
        _owned?.Dispose();
        _owned = null;
    }

    public void Dispose() => Stop();
}
