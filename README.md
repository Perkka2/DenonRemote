# Denon Remote

A fast replacement for the web interface built into Denon AVR receivers — for the
**AVR-X4100W** and **AVR-X2500H**, and anything speaking the same control protocol.

The receivers' own page does a full HTTP round trip per action and re-reads the whole
status document each time. This keeps the control socket open instead, so a tap is a
few bytes on a connection that is already up, and changes made from the physical
remote or the front panel appear here immediately.

Blazor Server on .NET 8. No account, no cloud, nothing leaves the network.

<img src="docs/images/remote.png" width="420" alt="The Remote tab: power, volume, inputs, sound mode, Quick Select and scenes">

## Running it

```bash
dotnet run
```

Open <http://localhost:5080>. It listens on `0.0.0.0:5080`, so from a phone on the same
wifi use `http://<your-machine>.local:5080`. Add it to the home screen on iOS and it
opens full-screen.

On first run: **Setup → Scan for receivers**, or add an IP by hand if your network
blocks SSDP. Receivers and scenes live in `~/.denonremote/`, or in the folder named
by `--data` or the `DENONREMOTE_DATA` environment variable.

Builds that need no .NET installed are attached to each
[release](../../releases) for macOS, Windows and Linux, on both Intel and ARM.

### From the menu bar or the tray

The macOS and Windows downloads come with a small companion that lives in the menu
bar or the system tray. Open **Denon Remote.app** on a Mac, or
**DenonRemoteTray.exe** on Windows, instead of the program itself:

* It starts Denon Remote in the background, with no terminal window, and stops it
  again when you quit. If a copy is already running it uses that one and leaves it
  running.
* Its menu has the main zone's power, mute, volume and input for each receiver, and
  the cover, title and play controls while music is playing. On a Mac that is the
  menu itself; on Windows a left-click opens a panel and a right-click the menu.
* The icon dims when every receiver is in standby, and shows an exclamation mark
  when the app cannot be reached. A receiver has a green dot when it is on, a grey
  one in standby and a red exclamation mark when it has stopped answering.
* **Server Address** points it at a Denon Remote on another machine, such as the
  container below, when you would rather not run one here. **Start at Login** is off
  until you tick it.

Everything else is still done on the pages; **Open Denon Remote** takes you there.

The Windows one is new and little tested. Neither is signed. On a
Mac, open the app once, then allow it under System Settings → Privacy & Security.

### In a container

For a machine that is always on. Each release also publishes an image for x64 and
ARM64, as `git.idetorka.se/perkka/denonremote` and `ghcr.io/perkka2/denonremote`:

```bash
docker run -d --name denonremote --restart unless-stopped \
  --network host -v denonremote:/data \
  git.idetorka.se/perkka/denonremote:latest
```

Then open `http://<that-machine>:5080`. Settings are kept in `/data`.

`--network host` is what lets **Scan for receivers** work: discovery is multicast,
which does not cross Docker's bridge. It needs Linux. Without it, publish the port
with `-p 5080:5080` and add receivers by IP address.

The container runs as root so that it can write to whatever is mounted on `/data`.
To run it as yourself, mount a folder you own and add `--user "$(id -u):$(id -g)"`.

## What it does

**Remote** — power, volume, mute, inputs and sound mode, per zone. Zone 2 and Zone 3
appear only if the receiver has them. Input names, zone names and Quick Select names
come from the unit itself, so the grid shows what you named things and hides inputs
you deleted. Quick Select 1–4 are the receiver's own slots; scenes are app-side presets
that set input, volume, sound mode and the other zones together — something the
hardware can't do. When saving one you choose which of those it sets, so a scene can
switch input without touching the volume; Edit renames, reorders and updates them.

**Sound** — the settings buried deepest in the on-screen menu: tone, channel trims,
Audyssey, Dynamic Volume, Restorer, and the full Surround Parameter menu. The app asks
about all of them and shows the ones this receiver answered for, so what you see
applies to your setup.

<img src="docs/images/sound.png" width="420" alt="The Sound tab: tone, Audyssey, channel levels and surround parameters">

**EQ** — the 9-band graphic EQ. This is not in Denon's published control protocol, nor
in Home Assistant's `denonavr` integration; each generation drives it from its own
setup UI over HTTP, and both mechanisms were read off the receivers rather than
guessed. See [docs/protocol.md](docs/protocol.md).

<img src="docs/images/eq.png" width="420" alt="The EQ tab: nine bands with speaker and channel selection">

**Setup** — the receiver's own configuration, read live and shown in its own words:
amp assign, speaker config, distances, levels, crossovers, HDMI, input assign, zone
setup, and the rest. The menus, their order and their names come from the receiver
each time rather than from a list kept here, so a unit with settings this one has
never seen shows them anyway.

<img src="docs/images/setup.png" width="420" alt="The Setup tab: the receiver's own menus with a speaker configuration page open">

**Playing** — now playing and transport. The X2500H has HEOS; the X4100W predates it
and is driven through the interface its own web UI uses.
**Music** — browse and search the HEOS sources (local library, playlists, favorites,
TuneIn and the streaming services the HEOS account has) and play or queue what is found.
The **Rooms** panel on the Playing tab lists every HEOS player on the network: pick which
to control, group rooms, and set their volumes — a grouped set gets one fader and one
mute for the whole group, alongside each room's own.

A HEOS-only speaker or link has no receiver to remote, so it gets just Playing and Music,
with volume and mute added. Neither it nor browsing has been tried on real hardware.

<img src="docs/images/player.png" width="420" alt="The Playing tab: track information with transport and repeat controls">

**System**, **Menu**, **Tuner** — ECO mode, dimmer, auto-standby, HDMI routing; the
cursor pad for the on-screen menus; frequency and presets while the tuner is selected.

**Guardrails** — a per-receiver volume ceiling nothing can exceed, a confirm step for
a big slider jump, a sleep timer, and a night mode.

**Protocol console** — send any raw command and watch both directions live. This is
the tool for working out commands that aren't in the protocol document.

**HTTP API** — power, volume, inputs, sound mode, Quick Select, scenes and what is
playing, for a shortcut, a Stream Deck button or a cron job, held to the same volume
ceiling as the pages. A live event stream lets Home Assistant and the like follow
along without polling. See [docs/api.md](docs/api.md).

```bash
curl -X POST 'http://localhost:5080/api/receivers/Living%20Room/scenes/Movie%20night'
```

## A few things worth knowing

Every phone, tablet and laptop looking at the app shares one socket per receiver and
sees the same live state, which also sidesteps the receivers' limit on concurrent
control connections.

Every command verifies itself. The receiver answers a command it accepted and stays
silent on one it doesn't support, so each change is followed by a query. A command
that goes unanswered is reverted in the UI and reported as unsupported rather than
sitting there looking applied.

The app never guesses on the receiver's behalf. Where it can read something from the
unit — names, menus, allowed values, which settings apply — it does, and where the
unit won't say, it says so instead of inventing a default.

Volume is shown as the number on the receiver's front panel.

## Documentation

* [docs/api.md](docs/api.md) — the HTTP API for scripts and buttons.
* [docs/protocol.md](docs/protocol.md) — the undocumented HTTP interfaces: the graphic
  EQ on both generations, the setup API, the pre-HEOS network player, and how they
  were found.
* [docs/maintaining.md](docs/maintaining.md) — building and releasing, the layout of
  the source, the self-test, and the things that will bite whoever touches this next.

## Status

Runs against both receivers on a home network. Checks:

```bash
dotnet run -- --self-test
```

Checks over the parts that have actually had bugs — protocol parsing, command
encoding, both graphic-EQ payload shapes, the setup API's XML, the network player's
two screen modes, and the request pacing. It's a flag on the app rather than a test
project, so it needs no packages and runs anywhere the app runs; the publish script
and the release workflow both run it before building.

Beyond that the app is driven through a headless browser against stand-ins that speak
the control protocol, the HEOS command line and the HTTP endpoints — including the
real captured setup pages from both receivers.
