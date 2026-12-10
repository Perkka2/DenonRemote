using System.Security.Cryptography;
using System.Text;
using DenonRemote.Models;

namespace DenonRemote.Services;

/// <summary>What a receiver is playing from the network, for the HTTP API.</summary>
/// <param name="State">"playing" or "paused"; null where the receiver does not say.</param>
/// <param name="Art">Path of the cover on this app, or null when there is none.</param>
public sealed record ApiPlaying(
    string? Title, string? Artist, string? Album, string? Service, string? State, string? Art);

/// <summary>
/// One answer to "what is playing, and can it be skipped" over two very different
/// players. A HEOS unit says so outright. A pre-HEOS one only describes its screen,
/// which is a track while the heading reads Now Playing and a menu the rest of the
/// time - so that is the only time it is read as a track.
/// </summary>
public static class Playback
{
    /// <summary>The inputs that play through the network player rather than a socket on the back.</summary>
    private static readonly HashSet<string> PlayerSources = new(StringComparer.OrdinalIgnoreCase)
    {
        "NET", "SERVER", "IRADIO", "FAVORITES", "USB/IPOD", "USB", "IPOD", "BT",
        "SPOTIFY", "PANDORA", "SIRIUSXM", "FLICKR", "LASTFM", "NAPSTER",
    };

    public static readonly string[] Actions = ["play", "pause", "toggle", "next", "previous", "stop"];

    public static ApiPlaying? Describe(DenonClient client)
    {
        var art = ArtSource(client) is { } source
            ? $"/api/receivers/{client.Config.Id}/playing/art?v={Tag(source)}"
            : null;

        if (client.Heos is { } heos)
            return FromHeos(heos.State, client.HeosOnly || client.State.Power == true, art);

        return client.NetAudio is { } player
            ? FromScreen(player.State, ActiveSources(client), art)
            : null;
    }

    /// <summary>The picture's real address, on the receiver or wherever the service keeps it.</summary>
    public static string? ArtSource(DenonClient client)
    {
        if (client.Heos is { } heos)
            return string.IsNullOrWhiteSpace(heos.State.ImageUrl) ? null : heos.State.ImageUrl;

        return client.NetAudio?.ArtUrl(client.Config.Host);
    }

    /// <summary>
    /// Carries out a transport action. Null when it was sent, otherwise why not.
    /// </summary>
    public static async Task<string?> ActAsync(DenonClient client, string action, CancellationToken ct)
    {
        if (Describe(client) is null) return "nothing is playing that can be steered";

        if (client.Heos is { } heos)
        {
            switch (action)
            {
                case "play": heos.Play(); break;
                case "pause": heos.Pause(); break;
                case "toggle": heos.TogglePlay(); break;
                case "next": heos.Next(); break;
                case "previous": heos.Previous(); break;
                case "stop": heos.Stop(); break;
            }
            return null;
        }

        if (client.NetAudio is not { } player) return "nothing is playing that can be steered";

        var host = client.Config.Host;
        switch (action)
        {
            // This player has one button for both and does not say which state it is in.
            case "play" or "pause":
                return "this receiver only has play/pause as one button - use toggle";
            case "toggle": await player.PlayPause(host, ct); break;
            case "next": await player.Next(host, ct); break;
            case "previous": await player.Rewind(host, ct); break;
            case "stop": await player.Stop(host, ct); break;
        }
        await player.RefreshAsync(host, ct);
        return null;
    }

    // ---------------------------------------------------------------- the parts worth checking

    internal static ApiPlaying? FromHeos(HeosState state, bool powered, string? art)
    {
        // Through one connection the app can steer another HEOS player; what that one
        // is playing is not what this receiver is playing.
        if (!powered || !state.Connected || !state.SelectedIsHost || !state.HasTrack) return null;

        var playState = state.PlayState?.ToLowerInvariant() switch
        {
            "play" => "playing",
            "pause" => "paused",
            _ => null,
        };
        if (playState is null) return null;

        var song = Clean(state.Song);
        return new ApiPlaying(
            song ?? Clean(state.Station),
            Clean(state.Artist),
            Clean(state.Album),
            song is null ? null : Clean(state.Station),
            playState,
            art);
    }

    internal static ApiPlaying? FromScreen(NetAudioState state, IEnumerable<string?> activeSources, string? art)
    {
        if (!state.Known || !state.Playing) return null;
        // The screen keeps its last track after the input has moved on to the TV.
        if (!activeSources.Any(source => source is not null && PlayerSources.Contains(source))) return null;

        string? Line(int index) => index < state.Lines.Count ? Clean(state.Lines[index]) : null;

        var title = Line(1);
        if (title is null) return null;

        return new ApiPlaying(title, Line(2), Line(4) ?? Line(3), Clean(state.Service), null, art);
    }

    /// <summary>The inputs of the zones that are switched on.</summary>
    internal static IEnumerable<string?> ActiveSources(DenonClient client) =>
        client.Zones.Select(client.State.Zone).Where(zone => zone.Power == true).Select(zone => zone.Source);

    /// <summary>Whether polling the pre-HEOS player is worth a request right now.</summary>
    internal static bool Listening(DenonClient client) =>
        ActiveSources(client).Any(source => source is not null && PlayerSources.Contains(source));

    /// <summary>A short name for one picture, so a client can tell when it has changed.</summary>
    internal static string Tag(string source) =>
        Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(source)))[..12].ToLowerInvariant();

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
