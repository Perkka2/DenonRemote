namespace DenonRemote.Tray;

/// <summary>
/// The tray's own checks, run with --self-test like the app's. They cover what can
/// be checked without a screen or a network: reading the event stream and the API's
/// documents, addresses as people type them, and what the menu is told.
/// </summary>
public static class TrayChecks
{
    private static int _passed, _failed;

    public static int Run()
    {
        _passed = _failed = 0;

        Events();
        Documents();
        Addresses();

        Console.WriteLine();
        Console.WriteLine($"  {_passed} passed, {_failed} failed");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(string what, bool ok)
    {
        if (ok) _passed++;
        else _failed++;
        Console.WriteLine($"  {(ok ? "ok  " : "FAIL")}  {what}");
    }

    private static void Events()
    {
        var reader = new EventReader();
        Check("a comment is not an event", reader.Feed(": still here") is null && reader.Feed("") is null);
        Check("retry advice is not an event", reader.Feed("retry: 3000") is null && reader.Feed("") is null);

        reader.Feed("event: receiver");
        Check("an event waits for its blank line", reader.Feed("data: {\"id\":\"a\"}") is null);
        Check("and is then given whole", reader.Feed("") is { Name: "receiver", Data: "{\"id\":\"a\"}" });

        reader.Feed("data: plain");
        Check("an event without a name is a message", reader.Feed("") is { Name: "message", Data: "plain" });

        reader.Feed("event: gone");
        reader.Feed("data:{\"id\":\"b\"}");
        Check("the space after the colon is optional", reader.Feed("") is { Name: "gone", Data: "{\"id\":\"b\"}" });
        Check("nothing is left over for the next one", reader.Feed("") is null);
    }

    private const string Living = """
        {"id":"3f9a1c2e","name":"Living Room Cinema","model":"AVR-X4100W","host":"10.0.1.5","online":true,
         "asleep":false,"power":true,"soundMode":"STEREO","maxVolume":60,
         "zones":[{"zone":1,"name":"Main zone","power":true,"volume":45.5,"mute":false,"source":"NET","sourceName":"Online Music"},
                  {"zone":2,"name":"Zone 2","power":false,"volume":30,"mute":false,"source":"TV","sourceName":"TV Audio"}],
         "sources":[{"code":"NET","label":"Online Music"},{"code":"TV","label":"TV Audio"}],
         "playing":{"title":"Teardrop","artist":"Massive Attack","album":"Mezzanine","service":"Spotify",
                    "state":null,"art":"/api/receivers/3f9a1c2e/playing/art?v=c2c6faf4172f"}}
        """;

    private static void Documents()
    {
        var living = ApiReader.Receiver(Living);
        Check("a receiver is read, fields the tray does not know skipped",
            living is { Id: "3f9a1c2e", Name: "Living Room Cinema", MaxVolume: 60, Online: true });
        Check("the main zone is the one steered", living?.Main is { Zone: 1, Volume: 45.5, Source: "NET" });
        Check("the volume reads as on the app's pages", living?.VolumeText == "-34.5 dB");
        Check("what is playing comes with it",
            living?.Playing is { Title: "Teardrop", State: null, Art: "/api/receivers/3f9a1c2e/playing/art?v=c2c6faf4172f" });
        Check("its inputs are listed by code and name", living?.Sources is [{ Code: "NET", Label: "Online Music" }, _]);
        Check("it is on", living is { Status: ReceiverStatus.On, MainOn: true });

        var standby = living! with { Power = false };
        Check("a unit in standby is standby, whatever its zones last said",
            standby is { Status: ReceiverStatus.Standby, MainOn: false });
        Check("eco standby is standby, not a fault",
            (living with { Online = false, Asleep = true, Power = null }).Status == ReceiverStatus.Standby);
        Check("one that stopped answering is neither",
            (living with { Online = false }).Status == ReceiverStatus.NotAnswering);
        Check("with only Zone 2 playing the main zone's controls stay off",
            (living with { Zones = [living.Zones![0] with { Power = false }, living.Zones[1] with { Power = true }] })
                is { Status: ReceiverStatus.On, MainOn: false });
        Check("a HEOS speaker has no zones and is on while it answers",
            (living with { Zones = [], Power = null }) is { Status: ReceiverStatus.On, Main: null });

        Check("a document that is not one is turned down", ApiReader.Receiver("<html>") is null);
        Check("a removed receiver is named by id", ApiReader.GoneId("{\"id\":\"3f9a1c2e\"}") == "3f9a1c2e");

        var view = new TrayView(new Uri("http://localhost:5080"), true, null, [standby], standby);
        Check("the icon dims when nothing is on", view.AllStandby);
        Check("and not when something is", !(view with { Receivers = [living] }).AllStandby);
        Check("nor when the app cannot be reached - that is the warning's job", !(view with { Reachable = false }).AllStandby);
    }

    private static void Addresses()
    {
        static string? Parsed(string? typed) => TraySettings.Parse(typed)?.ToString();

        Check("nothing typed means this machine", Parsed("") == "http://localhost:5080/" && Parsed(null) == "http://localhost:5080/");
        Check("a bare address gets the app's port", Parsed("10.0.1.5") == "http://10.0.1.5:5080/");
        Check("a port that was typed is kept", Parsed("nas.local:8080") == "http://nas.local:8080/");
        Check("port 80 too, when asked for", Parsed("http://10.0.1.5:80") == "http://10.0.1.5/");
        Check("a full address is taken as it is", Parsed(" http://10.0.1.5:5080/ ") == "http://10.0.1.5:5080/");
        Check("https keeps its own port", Parsed("https://remote.example.com") == "https://remote.example.com/");
        Check("something that is no address is refused", Parsed("ftp://x") is null && Parsed("http://") is null);
        Check("this machine is known by any of its names",
            TraySettings.Parse("127.0.0.1")!.IsLoopback && TraySettings.Parse("localhost:5080")!.IsLoopback);
        Check("and another machine is not", !TraySettings.Parse("10.0.1.5")!.IsLoopback);
    }
}
