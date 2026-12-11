using System.Runtime.InteropServices;
using DenonRemote.Tray;
using DenonRemote.Tray.Mac;

// The menu-bar companion to Denon Remote, for macOS.
//
//   DenonRemoteTray              the menu-bar icon
//   DenonRemoteTray --self-test  run the tray's checks and exit (works on any OS)

if (args.Contains("--self-test")) return TrayChecks.Run();

if (!OperatingSystem.IsMacOS())
{
    Console.Error.WriteLine("This is the macOS menu-bar app. On Windows, run DenonRemoteTray.exe from the Windows download.");
    return 2;
}

if (!SingleInstance.TryAcquire()) return 0;      // already in the menu bar

LoginItem.Renew();

var model = new TrayModel(TraySettings.Load(), ServerProgram);

// Logging out, or a plain kill, should not leave the app this menu started behind.
using var term = PosixSignalRegistration.Create(PosixSignal.SIGTERM, _ => model.Dispose());
using var interrupt = PosixSignalRegistration.Create(PosixSignal.SIGINT, _ => model.Dispose());

MenuBarApp.Run(model);
return 0;

// Inside "Denon Remote.app" the app's own program sits in Resources/Server. Outside a
// bundle - a build being tried out - DENONREMOTE_SERVER can name one.
static string? ServerProgram()
{
    if (Environment.GetEnvironmentVariable("DENONREMOTE_SERVER") is { Length: > 0 } named) return named;

    var here = AppContext.BaseDirectory;
    string[] places =
    [
        Path.Combine(here, "..", "Resources", "Server", "DenonRemote"),
        Path.Combine(here, "DenonRemote"),
    ];
    return places.Select(Path.GetFullPath).FirstOrDefault(File.Exists);
}
