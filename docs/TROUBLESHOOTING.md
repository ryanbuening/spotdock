# Troubleshooting

## The widget stays hidden while Spotify is playing

SpotDock shows up whenever **Spotify Desktop** or the **Spotify Web PWA**
(Edge, Chrome, Brave, Vivaldi) publishes an active track to the Windows media
session (SMTC). If nothing appears:

1. **Update Spotify Desktop.** Old versions of the desktop app didn't publish to
   the Windows media session at all. Install the latest from spotify.com or the
   Microsoft Store.
2. **Enable Spotify's media-key overlay.** In Spotify: **Settings → Display →
   turn on "Show desktop overlay when using media keys."** On some versions
   Spotify only publishes the current track to the Windows media session when
   this is on.
3. **Check the music is playing on this PC** — if you're casting to a phone or
   speaker via Spotify Connect, there's no local session to read.
4. **Using Spotify Web in a browser?** SpotDock filters SMTC sessions to
   Spotify Desktop and installed Spotify PWAs (`open.spotify.com` / Chromium
   Spotify PWA app ID), so regular browser tabs may use the browser's generic
   session ID rather than the Spotify PWA ID. Install `open.spotify.com` as a
   PWA (App) in Edge, Chrome, Brave, or Vivaldi.
5. **Check Windows itself:** play a song in Spotify and press a volume key.
   If the Windows volume popup does *not* show the track name either, your
   Windows is missing media integration — common on Windows 11 **"N" editions**.
   Fix: Settings → Apps → Optional features → *Add a feature* → install
   **Media Feature Pack**, then reboot.

## Antivirus / Smart App Control flags the installer or executable

Unsigned single-file .NET executables and installers can trigger heuristic
warnings in some antivirus engines or Smart App Control. The full source code is
public in this repository if you prefer to inspect and build it yourself with
`dotnet publish src/SpotDock/SpotDock.csproj -c Release -o artifacts/publish`.

## The widget overlaps something / sits in the wrong place

- Drag and hold (~250 ms) on the artwork or title/artist area to reposition manually.
- Found a layout the auto-positioning handles badly? Please
  [open an issue](https://github.com/ryanbuening/spotdock/issues)
  with a screenshot of your full taskbar.
