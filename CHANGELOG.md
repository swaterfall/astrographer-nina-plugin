# Changelog

## 1.0.0.3

- Frame previews are off until you turn them on, as the README always said. They were on by default; anyone who
  wants them ticks "Send a small preview of each frame" on the plugin's page, once, after updating.
- Unlinking, or turning previews off, drops a preview still waiting to be sent, so it can never go to another
  account linked later.
- Light frames saved outside a sequence no longer take a plan or an end time from one that has finished, or
  that is only loaded.
- Releases are built by GitHub Actions from the version's tag, so the assemblies name the commit they came from.
- Tells the Astrographer app when each of a sequence's light exposures of 30 s or more starts and when it ends,
  so the phone can count it down. Needs an app version that shows it.

## 1.0.0.2

- Follows NINA's simple sequencer as well as the advanced one: its targets, the frames it plans (shown as
  12/50) and when it should finish.
- A sequence that NINA's pre-sequence checklist stops, or that is cancelled there, no longer shows on the phone
  as a finished night with no frames: a session starts only once the sequence is really running, or at its
  first light frame.
- The estimated end now comes from the frames still to take (each exposure plus the profile's estimated
  download time), for both sequencers. Before, NINA gave no estimate and none was shown.

## 1.0.0.1

- The test server setting takes plain `http://` only for this computer or the local network; anywhere else it
  must be `https://`, so the link's token never crosses the internet unencrypted.
- After the server setting changes, linking waits until NINA has been restarted, so a link is always made with
  the server the plugin will send to.

## 1.0.0.0

The first release.

- Links NINA to an Astrographer account with a six-character code typed into the app.
- Sends each imaging session as it happens: a run of the advanced sequence, or light frames saved outside one.
- Live on the iPhone (lock screen, Dynamic Island, Apple Watch) and on Android (a Live Update).
- Push notifications when guiding is lost, focus goes soft, an autofocus run fails, conditions turn unsafe,
  the sequence stops with an error, NINA goes quiet, and when the night is done.
- An optional small preview of each new frame.
- Events wait on disk and are retried when the internet drops.
