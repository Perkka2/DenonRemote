using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DenonRemote.Tray;

// The parts of the app's HTTP API the tray uses - see docs/api.md. Only what is
// read is declared; the rest of each document is skipped.

public sealed record ApiInfo(string? Name, string? Version);
public sealed record ApiError(string? Error);
public sealed record ApiGone(string Id);
public sealed record ApiSource(string Code, string Label);
public sealed record ApiZone(int Zone, string? Name, bool? Power, double? Volume, bool? Mute, string? Source, string? SourceName);
public sealed record ApiPlaying(string? Title, string? Artist, string? Album, string? Service, string? State, string? Art);

public sealed record ApiReceiver(
    string Id,
    string Name,
    string? Model,
    bool Online,
    bool Asleep,
    bool? Power,
    double MaxVolume,
    IReadOnlyList<ApiZone>? Zones,
    IReadOnlyList<ApiSource>? Sources,
    ApiPlaying? Playing)
{
    /// <summary>The zone the tray steers. A HEOS speaker has none.</summary>
    [JsonIgnore]
    public ApiZone? Main => Zones?.FirstOrDefault(zone => zone.Zone == 1);

    [JsonIgnore]
    public ReceiverStatus Status =>
        !Online && !Asleep ? ReceiverStatus.NotAnswering
        : Power == true || (Zones is null or { Count: 0 } && Online) ? ReceiverStatus.On
        : ReceiverStatus.Standby;

    /// <summary>The main zone is on, so its volume, mute and input can be set.</summary>
    [JsonIgnore]
    public bool MainOn => Online && Power == true && Main?.Power == true;

    /// <summary>The volume the way the app's own pages show it: the front-panel number less 80.</summary>
    [JsonIgnore]
    public string VolumeText => Main?.Volume is { } volume
        ? (volume - 80).ToString("0.0", CultureInfo.InvariantCulture) + " dB"
        : "–";
}

public enum ReceiverStatus
{
    On,
    Standby,
    /// <summary>The app has lost touch with it - not the same as switched off.</summary>
    NotAnswering,
}

/// <summary>Source-generated, so the tray can be trimmed down to what it uses.</summary>
[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, WriteIndented = true)]
[JsonSerializable(typeof(ApiInfo))]
[JsonSerializable(typeof(ApiError))]
[JsonSerializable(typeof(ApiGone))]
[JsonSerializable(typeof(ApiReceiver))]
[JsonSerializable(typeof(List<ApiReceiver>))]
[JsonSerializable(typeof(TraySettings))]
internal sealed partial class ApiJson : JsonSerializerContext;

public static class ApiReader
{
    public static ApiReceiver? Receiver(string json)
    {
        try { return JsonSerializer.Deserialize(json, ApiJson.Default.ApiReceiver); }
        catch (JsonException) { return null; }
    }

    public static string? GoneId(string json)
    {
        try { return JsonSerializer.Deserialize(json, ApiJson.Default.ApiGone)?.Id; }
        catch (JsonException) { return null; }
    }
}
