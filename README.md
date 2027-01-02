# Astrographer Mobile Notifications for N.I.N.A.

A plugin for [N.I.N.A.](https://nighttime-imaging.eu/) that sends your imaging session, as it happens, to the
[Astrographer](https://astrographer.app/apps/) app for iPhone and Android:

- **Live on your lock screen.** On iPhone, a Live Activity on the lock screen, in the Dynamic Island and on
  Apple Watch; on Android, a Live Update in the status bar and on the lock screen. The target, frames done and
  to go, the estimated end of the night, and the filter, HFR and guiding RMS of the latest frame.
- **Push notifications** when guiding is lost, focus goes soft, an autofocus run fails, conditions turn unsafe,
  the sequence stops with an error, NINA goes quiet (the computer, NINA or its internet may be down), and when
  the night is done.
- **Frame previews**, off unless you turn them on: a small JPEG of each new frame on the session's page in the app.

The plugin is free and needs a free Astrographer account. It needs NINA 3.2 or later.

## Using it

1. Install it from NINA's plugin manager (Plugins › Available), then restart NINA.
2. Open Options › Plugins › Astrographer Mobile Notifications and press **Link**. A code like `ABC-123` shows.
3. In the Astrographer app, open Account › NINA › Connect NINA and type the code.

From then on each session shows on your phone: every run of a sequence, from the simple sequencer or the
advanced one, and light frames saved outside a sequence (that session ends after 30 minutes without another
light frame). A sequence that NINA's pre-sequence checklist stops never starts one, and nor do snapshots,
flats and darks.

### What it sends, and where

Only to Astrographer's server (`https://astrographer.app`), over HTTPS, and only while linked: the profile and
target names, the target's coordinates, when each light exposure of 60 s or more starts and ends, each light frame's filter, exposure, HFR, star count, guiding RMS and
sensor temperature, autofocus runs, meridian flips, guiding stopping and starting, the safety monitor's state,
and errors that stop the sequence. With previews on, a small JPEG of each light frame. Nothing is sent for
flats, darks or snapshots. The link's token is kept with Windows DPAPI, readable only by your Windows user,
in `%LOCALAPPDATA%\NINA\AstrographerPlugin`. Unlink from the app, or press Unlink on the plugin's page.
Astrographer's privacy policy: <https://astrographer.app/privacy/>.

## Parts

- `src/Astrographer.Nina.Core`: plain .NET 8, no NINA or Windows, so it builds and is tested anywhere.
  - `PluginApi`: Astrographer's `nina/plugin/` endpoints (link, poll, me, events, preview).
  - `Linker`: linking by a code typed into the app.
  - `SessionTracker`: what NINA reports, as the server's events. Guiding counts as lost only after 90 s, and
    not while NINA paused it for autofocus or a meridian flip. A heartbeat goes every 5 minutes with nothing
    else to send, so the server can tell a quiet spell from a computer gone silent.
  - `EventQueue` and `Sender`: events kept in a file until sent, with retries that back off up to 5 minutes;
    only the newest preview, sent after its frame.
  - `Plan`: a sequence's exposure steps added up into the frames planned and the time left.
- `src/Astrographer.Nina`: the plugin NINA loads (.NET 8, WPF).
  - `NinaWatcher`: hooks NINA's sequence, image-saved, guider, mount, safety monitor and focuser events;
    works out planned frames and the estimated end from the sequence; shrinks each frame to a JPEG.
  - `Connection`: the link, the token and settings.
  - `Options.xaml`: its page under Options › Plugins.

A failed autofocus run is inferred: NINA reports only successful ones, so a run that started and never said
so counts as failed once a frame, another run or the end of the sequence comes.

## Building and testing

Builds on Windows, macOS or Linux (`EnableWindowsTargeting`), though only Windows runs NINA.

    dotnet test tests/Astrographer.Nina.Core.Tests

`./package.sh` runs the tests, builds the release and zips it as
`artifacts/AstrographerMobileNotifications-<version>.zip`, printing its SHA-256. With changes not committed the
zip's name ends in `-dev`: it is for trying out, not for releasing. Pushing a tag `v<version>` releases: GitHub
Actions runs the same script on that commit and publishes the zip, with its SHA-256 for the manifest. To install
a build by hand, unzip it into `%LOCALAPPDATA%\NINA\Plugins\3.0.0\Astrographer Mobile Notifications\` and
restart NINA. The server is astrographer.app unless set under Advanced on the plugin's page.

To try a night against a server of your own, shown on a phone signed in to the linked account:

    ASTROGRAPHER_DEV_SERVER=http://localhost:9191 ASTROGRAPHER_DEV_TOKEN=nina_... ASTROGRAPHER_DEV_PAUSE=5 \
      dotnet test tests/Astrographer.Nina.Core.Tests --filter DevServerTests

## Licence

MIT. See [LICENSE](LICENSE).
