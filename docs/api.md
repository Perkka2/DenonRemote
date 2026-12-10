# HTTP API

For the things a button, a shortcut or a cron job wants: power, volume, input, sound
mode, Quick Select, scenes and what is playing. It is served by the app itself, on
the same port as the pages. A hub that wants to follow along rather than ask can
listen to [the event stream](#events).

```bash
curl http://localhost:5080/api/receivers
curl -X POST 'http://localhost:5080/api/receivers/Living%20Room/zones/1/volume?value=45'
curl -X POST 'http://localhost:5080/api/receivers/Living%20Room/scenes/Movie%20night'
```

A call goes through the same client the pages use. So it shares the one socket per
receiver, it shows up on every open page at once, each change is verified against
what the receiver reports, and **the volume ceiling applies** — night mode's lower
one included. The one guardrail it skips is the confirm step for a big jump, there
being nobody to ask.

## Conventions

* `{receiver}` is a receiver's id, or the name you gave it (any case, URL-encoded).
* Reads are `GET`. Anything that changes the receiver is `POST`, with its values in
  the query string and no body.
* A switch (`on=`) takes `true`, `false` or `toggle`; `on`/`off` and `1`/`0` work too.
* Volume is the number on the receiver's front panel, half steps allowed in the main
  zone.
* An input or sound mode is given by its protocol code (`BD`) or by its name
  (`Blu-ray`, or whatever the input was renamed to on the receiver).

Every successful call answers `200` with the receiver as it now stands — see below.
After a `POST` that is what was *asked for*. If the receiver does not confirm it
within a moment the value is put back, exactly as on the pages, so read the receiver
again if it matters.

## Routes

| | | |
|---|---|---|
| `GET`  | `/api` | app name and version |
| `GET`  | `/api/receivers` | every receiver |
| `GET`  | `/api/receivers/{receiver}` | one receiver |
| `POST` | `/api/receivers/{receiver}/power?on=` | the whole unit, on or to standby. `on=true` also wakes a unit from eco standby |
| `POST` | `/api/receivers/{receiver}/sound-mode?code=` | `STEREO`, `MOVIE`, `MUSIC`, `DIRECT` … |
| `POST` | `/api/receivers/{receiver}/quick-select/{1-4}` | recall one of the receiver's Quick Selects. `?zone=2` for another zone |
| `POST` | `/api/receivers/{receiver}/night-mode?on=` | night mode |
| `POST` | `/api/receivers/{receiver}/sleep?minutes=` | sleep timer, 1–120. `0` turns it off |
| `GET`  | `/api/receivers/{receiver}/scenes` | this receiver's scenes |
| `POST` | `/api/receivers/{receiver}/scenes/{scene}` | run a scene, by id or name |
| `POST` | `/api/receivers/{receiver}/zones/{zone}/power?on=` | one zone |
| `POST` | `/api/receivers/{receiver}/zones/{zone}/volume?value=` | set the volume |
| `POST` | `/api/receivers/{receiver}/zones/{zone}/volume?step=up` | one step `up` or `down` |
| `POST` | `/api/receivers/{receiver}/zones/{zone}/mute?on=` | mute |
| `POST` | `/api/receivers/{receiver}/zones/{zone}/source?code=` | input |
| `POST` | `/api/receivers/{receiver}/playing/{action}` | steer what is playing: `play`, `pause`, `toggle`, `next`, `previous` or `stop` |
| `GET`  | `/api/receivers/{receiver}/playing/art` | the cover of what is playing, as a picture |
| `GET`  | `/api/events` | every change as it happens — see [Events](#events) |

## A receiver

```json
{
  "id": "3f9a1c2e",
  "name": "Living Room",
  "model": "AVR-X2500H",
  "host": "10.0.1.197",
  "online": true,
  "asleep": false,
  "power": true,
  "soundMode": "STEREO",
  "nightMode": false,
  "maxVolume": 60,
  "sleepMinutes": null,
  "quickSelect": 2,
  "zones": [
    { "zone": 1, "name": "Main zone", "power": true, "volume": 45.5, "mute": false,
      "source": "BD", "sourceName": "Blu-ray" }
  ],
  "sources": [ { "code": "BD", "label": "Blu-ray" } ],
  "quickSelects": [ { "slot": 1, "name": "Movie" } ],
  "scenes": [ { "id": "8c1d02aa", "name": "Movie night" } ],
  "playing": {
    "title": "Teardrop", "artist": "Massive Attack", "album": "Mezzanine",
    "service": "Spotify", "state": "playing",
    "art": "/api/receivers/3f9a1c2e/playing/art?v=c2c6faf4172f"
  }
}
```

`maxVolume` is the ceiling in force right now. `asleep` means eco standby: the unit
has stopped answering its control port and needs `power?on=true`. A value the
receiver has not reported yet is `null`.

## What is playing

`playing` is there while the receiver is playing music it can steer — network
music, HEOS, Bluetooth, USB — and `null` the rest of the time: with the TV as the
input, in standby, or with the player stopped.

`state` is `playing` or `paused`. Receivers from before HEOS do not say which, and
there it is `null`; they also have play and pause as one button, so `play` and
`pause` are refused with a `409` and `toggle` is the one to use. On those receivers
`previous` goes back to the start of the track.

`art` is a path on this app, or `null` when there is no cover. The app fetches the
picture itself, so it works from anywhere the app can be reached, whether the
picture lives on the receiver or at the music service. The `v=` changes when the
cover does, which makes it safe to cache by address.

A receiver from before HEOS has to be asked what it is playing. The app asks while
someone is listening to the event stream or has its Now playing tab open, and once
for every `GET` of a receiver.

## Events

```bash
curl -N http://localhost:5080/api/events
```

One long response in the server-sent events format, which `curl`, a browser's
`EventSource` and Home Assistant can all read. It starts with every receiver as it
stands and then sends one whenever something about it changes:

```
event: receiver
data: { "id": "3f9a1c2e", "name": "Living Room", … }

```

The data is the whole receiver, exactly as `GET /api/receivers/{receiver}` gives it,
on one line. Nothing has to be remembered between events, and one that was missed
does not matter. A run of changes close together, such as a volume slider being
dragged, comes as a single event once it settles.

`?receiver=` limits the stream to one receiver, by id or name. A receiver removed
from the app is announced once as `event: gone` with `{ "id": "…" }`. A comment
line (`: still here`) goes out every 20 seconds so that the connection is not
taken for dead.

## Errors

An error is `{ "error": "…" }`, in words meant to be read.

| | |
|---|---|
| `400` | a value was missing or not understood; the message lists what is accepted |
| `403` | the request came from another web site — see below |
| `404` | no such receiver, zone, scene or route |
| `409` | that is a HEOS speaker, which has no receiver to control; or nothing is playing that could be steered |
| `502` | the cover could not be fetched from where it lives |
| `503` | the receiver is not connected, or is in eco standby |

## Who can call it

Anything on the network that can reach the app, the same as the pages: there is no
login. Two things are done about that.

There is no route for raw protocol commands. The console in the app is for that.

A request that carries an `Origin` header naming another site is refused. Browsers
add that header; curl, Shortcuts and Home Assistant do not. Without the check, any
web page opened by someone in the house could post to the app behind their back,
because these routes need no body and no special header.
