namespace DenonRemote.Tray;

/// <summary>Everything a menu is drawn from, as it stood at one moment.</summary>
/// <param name="Problem">Why the app cannot be reached, when it cannot.</param>
public sealed record TrayView(
    Uri Address,
    bool Reachable,
    string? Problem,
    IReadOnlyList<ApiReceiver> Receivers,
    ApiReceiver? Current)
{
    /// <summary>Dimmed icon: the app answers and nothing is switched on.</summary>
    public bool AllStandby => Reachable && !Receivers.Any(r => r.Status == ReceiverStatus.On);
}

/// <summary>
/// The tray without its user interface: it keeps up with the app, holds what the
/// menu shows, and turns clicks into API calls. The Mac and Windows apps draw
/// <see cref="View"/> and call the methods here; neither talks HTTP.
///
/// <see cref="Changed"/> is raised from background threads.
/// </summary>
public sealed class TrayModel : IDisposable
{
    /// <summary>
    /// How long a volume the tray asked for outranks what the app reports. Dragging
    /// the slider sends a run of values, and the echoes of the early ones would
    /// otherwise pull the knob back under the pointer.
    /// </summary>
    private static readonly TimeSpan VolumeHold = TimeSpan.FromSeconds(1.5);

    /// <summary>The least time between two volume commands while the slider moves.</summary>
    private static readonly TimeSpan VolumePace = TimeSpan.FromMilliseconds(150);

    private readonly object _gate = new();
    private readonly Func<string?> _serverProgram;
    private readonly LocalServer _server = new();
    private readonly TraySettings _settings;

    private readonly List<ApiReceiver> _receivers = [];
    private RemoteClient _client;
    private CancellationTokenSource _run = new();
    private bool _reachable;
    private string? _problem;

    private (string Id, double Value, DateTimeOffset Until)? _heldVolume;
    private (string Id, double Value)? _volumeWaiting;
    private bool _volumeSending;

    private (string Path, byte[] Bytes)? _art;

    public TrayModel(TraySettings settings, Func<string?> serverProgram)
    {
        _settings = settings;
        _serverProgram = serverProgram;
        _client = new RemoteClient(TraySettings.Parse(settings.Address) ?? new Uri(TraySettings.LocalAddress));
    }

    public event Action? Changed;

    /// <summary>Set to hear why a command was turned down. Called from background threads.</summary>
    public Action<string>? Refused { get; set; }

    public TrayView View
    {
        get
        {
            lock (_gate)
            {
                var list = _receivers.ToList();
                var current = list.FirstOrDefault(r => r.Id == _settings.Receiver) ?? list.FirstOrDefault();
                return new TrayView(_client.Address, _reachable, _problem, list, current);
            }
        }
    }

    public void Start() => _ = Task.Run(() => RunAsync(_client, _run.Token));

    /// <summary>Points the tray at another copy of the app. False when the address makes no sense.</summary>
    public bool SetAddress(string? typed)
    {
        if (TraySettings.Parse(typed) is not { } address) return false;

        _run.Cancel();
        _server.Stop();

        lock (_gate)
        {
            _client.Dispose();
            _client = new RemoteClient(address);
            _run = new CancellationTokenSource();
            _receivers.Clear();
            _reachable = false;
            _problem = null;
            _settings.Address = address.ToString().TrimEnd('/');
        }

        _settings.Save();
        Changed?.Invoke();
        Start();
        return true;
    }

    public void Select(string id)
    {
        lock (_gate) _settings.Receiver = id;
        _settings.Save();
        Changed?.Invoke();
    }

    /// <summary>Asks again now, for a "Try Again" in the menu.</summary>
    public void Retry()
    {
        _run.Cancel();
        lock (_gate) _run = new CancellationTokenSource();
        Start();
    }

    // ---------------------------------------------------------------- keeping up

    private async Task RunAsync(RemoteClient client, CancellationToken ct)
    {
        var wait = TimeSpan.FromSeconds(2);
        try
        {
            while (!ct.IsCancellationRequested)
            {
                // On this machine there may be nothing to talk to until it is started.
                var problem = client.Address.IsLoopback
                    ? await _server.EnsureAsync(client, _serverProgram(), ct)
                    : await client.ProbeAsync(ct) ? null : $"Can't reach Denon Remote at {Shown(client.Address)}";

                if (problem is null && await client.ReceiversAsync(ct) is { } receivers)
                {
                    lock (_gate)
                    {
                        _receivers.Clear();
                        _receivers.AddRange(receivers);
                        _reachable = true;
                        _problem = null;
                    }
                    Changed?.Invoke();
                    wait = TimeSpan.FromSeconds(2);

                    await client.ListenAsync(() => { }, Take, ct);
                    problem = $"Lost touch with Denon Remote at {Shown(client.Address)}";
                }

                lock (_gate)
                {
                    _reachable = false;
                    _problem = problem ?? $"Can't reach Denon Remote at {Shown(client.Address)}";
                }
                Changed?.Invoke();

                await Task.Delay(wait, ct);
                if (wait < TimeSpan.FromSeconds(15)) wait *= 2;
            }
        }
        catch (OperationCanceledException)
        {
            // Another address, or the tray is closing.
        }
    }

    public static string Shown(Uri address) => address.ToString().TrimEnd('/');

    private void Take(ServerEvent e)
    {
        switch (e.Name)
        {
            case "receiver" when ApiReader.Receiver(e.Data) is { } receiver:
                lock (_gate) Put(receiver);
                break;

            case "gone" when ApiReader.GoneId(e.Data) is { } id:
                lock (_gate) _receivers.RemoveAll(r => r.Id == id);
                break;

            default:
                return;
        }
        Changed?.Invoke();
    }

    /// <summary>Takes a receiver as the app reports it, less what the tray knows better.</summary>
    private void Put(ApiReceiver reported)
    {
        if (_heldVolume is { } held && held.Id == reported.Id)
        {
            if (DateTimeOffset.UtcNow < held.Until) reported = WithMain(reported, zone => zone with { Volume = held.Value });
            else _heldVolume = null;
        }

        var index = _receivers.FindIndex(r => r.Id == reported.Id);
        if (index < 0) _receivers.Add(reported);
        else _receivers[index] = reported;
    }

    private static ApiReceiver WithMain(ApiReceiver receiver, Func<ApiZone, ApiZone> change) => receiver with
    {
        Zones = receiver.Zones?.Select(zone => zone.Zone == 1 ? change(zone) : zone).ToList(),
    };

    // ---------------------------------------------------------------- what the menu does

    /// <summary>
    /// The On switch. It is the main zone's, but a unit in standby or eco standby has
    /// to be woken as a whole first - which brings the main zone up with it.
    /// </summary>
    public void SetPower(bool on)
    {
        if (Edit(r => r with { Power = on ? true : r.Power, Zones = WithMain(r, z => z with { Power = on }).Zones }) is not { } before) return;

        Send(on && (before.Power != true || before.Asleep)
            ? $"api/receivers/{before.Id}/power?on=true"
            : $"api/receivers/{before.Id}/zones/1/power?on={(on ? "true" : "false")}");
    }

    public void SetMute(bool on)
    {
        if (Edit(r => WithMain(r, z => z with { Mute = on })) is { } r)
            Send($"api/receivers/{r.Id}/zones/1/mute?on={(on ? "true" : "false")}");
    }

    public void SetSource(string code)
    {
        if (Edit(r => WithMain(r, z => z with { Source = code })) is { } r)
            Send($"api/receivers/{r.Id}/zones/1/source?code={Uri.EscapeDataString(code)}");
    }

    /// <summary>play, pause, toggle, next or previous.</summary>
    public void Transport(string action)
    {
        if (View.Current is { } r) Send($"api/receivers/{r.Id}/playing/{action}");
    }

    /// <summary>
    /// The slider. Called for every step of a drag; what goes to the app is paced, and
    /// always ends with the last value.
    /// </summary>
    public void SetVolume(double value)
    {
        string id;
        lock (_gate)
        {
            if (Current() is not { } r) return;

            value = Math.Round(Math.Clamp(value, 0, r.MaxVolume) * 2) / 2;
            id = r.Id;
            _heldVolume = (id, value, DateTimeOffset.UtcNow + VolumeHold);
            _receivers[_receivers.IndexOf(r)] = WithMain(r, z => z with { Volume = value, Mute = false });

            _volumeWaiting = (id, value);
            if (_volumeSending) return;
            _volumeSending = true;
        }

        _ = Task.Run(async () =>
        {
            while (true)
            {
                (string Id, double Value) next;
                lock (_gate)
                {
                    if (_volumeWaiting is not { } waiting)
                    {
                        _volumeSending = false;
                        return;
                    }
                    next = waiting;
                    _volumeWaiting = null;
                }

                await Post($"api/receivers/{next.Id}/zones/1/volume?value={next.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
                await Task.Delay(VolumePace);
            }
        });
    }

    /// <summary>The cover at a path the app gave. The last one is kept, since a menu asks often.</summary>
    public async Task<byte[]?> ArtAsync(string path)
    {
        RemoteClient client;
        lock (_gate)
        {
            if (_art is { } kept && kept.Path == path) return kept.Bytes;
            client = _client;
        }

        var bytes = await client.BytesAsync(path, CancellationToken.None);
        if (bytes is null) return null;

        lock (_gate) _art = (path, bytes);
        return bytes;
    }

    /// <summary>The address of the app's own pages, for "Open Denon Remote".</summary>
    public string PageAddress => Shown(View.Address);

    // ---------------------------------------------------------------- plumbing

    private ApiReceiver? Current() =>
        _receivers.FirstOrDefault(r => r.Id == _settings.Receiver) ?? _receivers.FirstOrDefault();

    /// <summary>
    /// Shows a change at once, ahead of the app confirming it; the next event from the
    /// app puts things right if it did not take. Answers with the receiver as it was.
    /// </summary>
    private ApiReceiver? Edit(Func<ApiReceiver, ApiReceiver> change)
    {
        ApiReceiver before;
        lock (_gate)
        {
            if (Current() is not { } current) return null;
            before = current;
            _receivers[_receivers.IndexOf(current)] = change(current);
        }
        Changed?.Invoke();
        return before;
    }

    private void Send(string path) => _ = Task.Run(() => Post(path));

    private async Task Post(string path)
    {
        RemoteClient client;
        lock (_gate) client = _client;

        try
        {
            if (await client.PostAsync(path, CancellationToken.None) is not { } refusal) return;

            Refused?.Invoke(refusal);
            // What was shown ahead of time did not happen: show what is.
            if (await client.ReceiversAsync(CancellationToken.None) is { } receivers)
            {
                lock (_gate)
                {
                    _heldVolume = null;
                    foreach (var receiver in receivers) Put(receiver);
                }
                Changed?.Invoke();
            }
        }
        catch (ObjectDisposedException)
        {
            // The address changed under a command on its way out.
        }
    }

    public void Dispose()
    {
        _run.Cancel();
        _server.Dispose();
        _client.Dispose();
    }
}
