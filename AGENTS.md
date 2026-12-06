# AGENTS.md

**SpotDock** is a Spotify-only fork of [Priler/now-playing-taskbar-widget](https://github.com/Priler/now-playing-taskbar-widget).
It supports **Spotify Desktop** (classic Win32 + Microsoft Store) and the
**Spotify Web PWA** (Edge, Chrome, Brave, Vivaldi) exclusively through the
Windows media session API (SMTC), while ignoring all other media apps and
websites.

## Architecture overview

- **Spotify SMTC reader (`MediaService.cs` + `SpotifySessionMatcher.cs`)**:
  Filters Windows SMTC sessions strictly via `SpotifySessionMatcher.IsSpotifyAppId`,
  matching Spotify Desktop (`"spotify"` in `SourceAppUserModelId`) and Spotify
  Web PWAs (`"open.spotify.com"` or Chromium's Spotify PWA ID
  `pjibgclleladliembfgfagdaldikeohf`), never falling back to other players or
  `GetCurrentSession()`. Shared across the process via `MediaService.Shared`.
- **Window activation (`SourceActivator.cs`)**: Clicking the widget activates
  the running Spotify window. For Spotify PWAs it finds the running browser
  window by the active track title or `"Spotify"` and never launches
  `shell:AppsFolder\<AUMID>` (which would spawn a second PWA window).
- **Visibility (`WidgetWindow.cs`)**: The widget is shown whenever Spotify has an
  active track (playing or paused, with a 1.2s grace period across track
  transitions) and hides whenever no track is loaded or Spotify is closed.

## What it consists of

| File | Role |
|---|---|
| `src/SpotDock/MediaService.cs` | Shared Windows SMTC reader (`MediaService.Shared`) filtered to Spotify Desktop & PWA sessions |
| `src/SpotDock/SessionSnapshotCache.cs` | Lock-free per-session cache of SMTC playback and timeline snapshots updated inside serialized callbacks |
| `src/SpotDock/SpotifySessionMatcher.cs` | Pure Spotify SMTC app-ID classification (`IsSpotifyDesktopAppId`, `IsSpotifyPwaAppId`, `IsSpotifyAppId`) |
| `src/SpotDock/SourceActivator.cs` | A click on the title reveals the running Spotify Desktop or Spotify PWA window |
| `src/SpotDock/WidgetWindow.cs` | Win32 layered taskbar window, positioning, animations, input, and native context menu |
| `src/SpotDock/UiStrings.cs` | English UI strings for menus, idle state, and update prompts |
| `src/SpotDock/D2DRenderer.cs` | Software Direct2D (`ID2D1DCRenderTarget`) + DirectWrite + WIC rendering into a 32-bpp DIB surface |
| `src/SpotDock/UiThread.cs` | STA message-only dispatch window and `UiSynchronizationContext` for async continuations |
| `src/SpotDock/NativeUia.cs` | AOT-safe native COM `IUIAutomation` helpers (`TaskbarAnchors.cs`) |
| `tests/SpotDock.Tests/` | xUnit tests for session matching, fullscreen tracking, settings, and release parsing |
| `build/setup.iss` | Inno Setup 6 installer script outputting into `artifacts/installer/` |

## Pitfalls already stepped on

- **The main window is not found by the absence of an owner alone.** Clicking the
  title did not open AIMP. Minimized to the tray, it has **eighteen** top-level
  windows without an owner, all hidden; several scored the same, the first one won
  — the `TAIMPQuickFileInfoWindow 'QFI'` popup. The widget honestly activated it,
  and from the outside the click simply did not work.
  What tells them apart is their style:

  ```
  TAIMPQuickFileInfoWindow 'QFI'    480x260   TOOLWINDOW
  TAIMPMainForm 'Ice Cube - ...'   1110x626   APPWINDOW CAPTION
  ```

  Service windows are marked `WS_EX_TOOLWINDOW` and never appear on the taskbar —
  they are skipped together with zero-sized ones. Then the score:
  `WS_EX_APPWINDOW` weighs most, then visibility, a title, a frame; on a tie the
  larger window wins.
- **A program that hides its window itself is only helped by a second launch.**
  For AIMP in the tray neither `SW_SHOW`, nor `SW_SHOWNORMAL`, nor `SW_RESTORE`
  works (verified): the window becomes active while staying hidden. Launching the
  same exe makes the already running copy show its window, and the second one
  exits at once — verified, only one process remains. This is done only when the
  window is still hidden, otherwise ordinary programs would get a second copy.
- **Fullscreen mode is detected by Z-order, not by the active window.** The check
  looked at `GetForegroundWindow`, and leaving a fullscreen video for another
  monitor made the window there active, the check stopped firing — and the widget
  popped up over the video (while the taskbar stayed hidden). Now the topmost
  window in Z-order ON ITS OWN monitor is taken, whoever is active:
  `EnumWindows` goes top to bottom, the first suitable window is the topmost one.
  Suitable means visible, not minimized, without an owner, not ours and **not
  cloaked according to DWM**: Store apps have plenty of windows that
  `IsWindowVisible` reports as visible although they are not on screen, and
  without the `DWMWA_CLOAKED` check exactly such a window ended up topmost.
  Measured on two monitors: on the external one the topmost window is a browser
  window exactly matching the monitor bounds — the widget hides.
  **Taskbars and small windows are skipped during the walk rather than stopping
  it.** Otherwise one foreign trinket on top of everything is enough to blind the
  check: on a single monitor a 36x45 window (`TkTopLevel`) was found on top, the
  search stopped at it and decided there was no fullscreen app — the widget popped
  up over the video again. A window smaller than half the monitor area counts as
  small; the first one that actually occupies the monitor decides.
- **The track source is per process, not per window.** `MediaService.Shared` is
  one shared instance for the process so all SMTC subscriptions live in one place.
- **A finished SMTC session stays in the list.** A listened-to voice message in
  Telegram (AyuGram) hung on the widget for hours: the session never goes away,
  and `GetCurrentSession()` keeps returning exactly it. The tell is
  `PlaybackStatus = Stopped` (measured: `status Stopped`, zero duration,
  `LastUpdatedTime` not set at all, so time cannot filter it out). Such sessions
  and `Closed` no longer take part in the selection. `Opened` and `Changing` are
  deliberately considered valid: `Changing` flashes by on every track change, and
  the widget would blink empty.
  The selection is also recomputed on `PlaybackInfoChanged`. It must be subscribed
  **for all sessions, not just the one being shown**: a stopped one does not make
  it into the selection, there is no subscription to it, and pressing Play in it
  goes unnoticed — the session list does not change, so `SessionsChanged` will not
  fire. Plus a check right in the track and timeline reads, in case the
  event never arrives at all.
- **The media session libraries are pinned in memory.** The widget crashed with
  `AccessViolationException` in `WinRT.IObjectReference.Finalize()` — silently,
  with no trace in `errors.log` (an exception on the finalizer thread is caught by
  nothing and kills the process). The reason: a WinRT object's method table is a
  COPY of pointers into the implementing library's code, and COM is free to unload
  it as soon as no references to its objects remain. The .NET-side reference lives
  until garbage collection and is released pointing into the unloaded image.
  Measured: `Windows.Media.MediaControl.dll` really is unloaded while the session
  object is still alive. The fix is `GetModuleHandleEx` with the `PIN` flag for
  `Windows.Media.MediaControl.dll` and `OneCoreUAPCommonProxyStub.dll` (the latter
  holds the method tables of sessions from other processes). Pinning happens on
  every session selection rather than once: the marshaling stub is only loaded
  together with the first foreign session. This is a known CsWinRT defect (issue
  337), fixed in the projections that ship with .NET 9 and newer; the widget now
  targets .NET 11, so the pinning is belt-and-braces. It is kept on purpose: the
  failure is a silent `AccessViolation` in the finalizer, so removing it should
  follow a long soak rather than a build that merely compiles.
- **WinRT is called only from `WinRtThread`.** All SMTC access goes through one
  long-lived thread, and it is deliberately MTA — the same apartment as the
  finalizer, so releasing needs no cross-apartment marshaling. On its own this did
  not fix the crash above (verified), but binding WinRT objects to temporary pool
  threads is wrong, and there is no reason to bring it back.
- **`Windows.Media.MediaControl.dll` has a lock-free race on cached session properties.**
  `GlobalSystemMediaTransportControlsSessionImpl::OnMediaPlaybackDataChangedEvent`
  queues its `WorkItem` via `SHTaskPoolQueueTask(3 /*MTA*/, 2 /*TO_SERIALIZED*/,
  m_uniqueContext, ...)`, so moving `WinRtThread` to STA does not prevent it:
  `WorkItem` always runs on an `SHCore` MTA worker thread and swaps
  `m_playbackInfo` (`[session+0x70]`) and `m_timelineProperties`
  (`[session+0x78]`) without a lock (`old->Release()` races with concurrent
  `GetTimelineProperties()` / `GetPlaybackInfo()` calls, causing `0xC0000005`
  in WRL `RuntimeClassImpl::Release`). Because `TO_SERIALIZED` + per-session
  `m_uniqueContext` serializes all `WorkItem` executions for a session and each
  `WorkItem` fires `PlaybackInfoChanged`, `TimelinePropertiesChanged`, and
  `MediaPropertiesChanged` synchronously before the next `WorkItem` runs,
  `MediaService` reads `GetPlaybackInfo()` and `GetTimelineProperties()` inside
  those serialized callbacks into `SessionSnapshotCache` (plus at most a
  one-time discovery seed when unset) and never calls them from `GetTimeline()`,
  `GetTrackAsync()`, or steady-state `PickSession()`.
- **The Windows 11 taskbar is drawn in XAML**, so classic `WinEvent`s never arrive
  for its buttons. The Start and weather positions are tracked by polling UIA
  with cached element references.
- **That UIA poll was the largest steady CPU cost.** An A/B with the poll switched
  off halved the process: 10.4% → 4.4% of one core (the same pair 17.0% → 2.2%),
  so the widget now polls once a second when idle (60 ms bursts while the bar is
  moving, driven by the hook) and asks for the properties in one batched call:
  a `CacheRequest` for name/bounds together with `FindAll`, and cached `Cached.*`
  reads instead of one cross-process call per element. The taskbar root element
  is cached too - it used to be created on every pass, even on a centred bar
  where the code never used it.
- **Per-tick checks are cached.** The position timer runs five times a second per
  window, so the fullscreen scan is cached for a second (the foreground hook
  clears it), the natural text width is measured via DirectWrite only when the
  track or DPI changes, the window layout size is computed deterministically in
  DIPs without a layout pass, the topmost re-assert is throttled to once a
  second (the foreground hook covers focus changes), and the theme registry read
  is cached for two seconds. The track poll is a 10 s safety net - SMTC events
  drive the real updates.
- **The window is a layered Win32 surface** (`WS_EX_LAYERED` +
  `UpdateLayeredWindow`), drawn with software Direct2D (`ID2D1DCRenderTarget`
  into a 32-bpp top-down DIB): zero D3D/DXGI GPU driver memory overhead, and a
  16 ms animation timer runs *only* while an animation is active. At rest the
  progress bar advances on a 200 ms step.
- **UI thread affinity requires `UiSynchronizationContext`.** Because there is no
  framework dispatcher, `UiThread.Initialize()` installs a custom
  `SynchronizationContext` backed by an `HWND_MESSAGE` window so every `await`
  continuation in `WidgetWindow` resumes on the UI thread instead of touching
  the single-threaded `ID2D1DCRenderTarget` or shared bitmaps from ThreadPool
  workers.
- **`shell:AppsFolder\<AUMID>` starts a NEW instance of a PWA.** Clicking the
  title opened a second Spotify: an installed PWA answers shell activation by
  launching, unlike a desktop app that just raises its window. For Spotify PWA
  SMTC sessions, `SourceActivator` skips `shell:AppsFolder` altogether and looks
  up the running browser window by the active track title (falling back to
  `"Spotify"`). For packaged Spotify Desktop builds (`!`), the running window is
  looked up first by process name and title before falling back to
  `shell:AppsFolder`.
- **The weather button holds both cards at once** - the shown one and the next
  ("32°C Sunny" with a right edge of 107 and "Temps to rise" at 154), at the same
  height and both with `IsOffscreen=False`. Geometry cannot tell them apart; the
  visible one is revealed by the button's own name ("Weather 32°C Sunny"), and the
  texts are filtered by it. While the maximum was taken, the widget parked by the
  invisible card and a fifty-pixel hole gaped on the left.
- **Measure consumption** only in steady state: the first ~40 seconds after
  startup go into JIT and warm-up, and the numbers are several times too high.
- **The context menu uses native `TrackPopupMenuEx`.** Before opening it, the
  widget temporarily clears `WS_EX_NOACTIVATE` and calls `SetForegroundWindow`
  so clicking outside dismisses the menu natively (no watchdog timer needed),
  then restores `WS_EX_NOACTIVATE` on return. Dark/light styling is applied via
  `uxtheme.dll` ordinals `#135`/`#136`.
  **Dismissing by clicking off activates the taskbar, which rises above the
  widget in the topmost band.** `EnsureAboveWindow` inserts the widget right
  above `Shell_TrayWnd` (skipping hidden/owned helper windows such as the
  taskbar's dormant `[0,0,0,0]` `tooltips_class32` window) so reassertion stays
  above the taskbar without jumping over the open menu, and `ShowContextMenu`
  avoids re-activating `Shell_TrayWnd` or stealing focus if another window was
  clicked.
- **The widget is owned by `Shell_TrayWnd` via `GWLP_HWNDPARENT`.** When the
  user clicks the tray overflow arrow, right-clicks taskbar icons, or
  click-and-holds to drag tray icons, Explorer continuously raises
  `Shell_TrayWnd` to `HWND_TOPMOST`. Any out-of-process WinEvent or timer
  reassertion runs asynchronously *after* `Shell_TrayWnd` jumps ahead for that
  frame, causing visible flicker. Making `Shell_TrayWnd` the widget's Win32
  owner forces `win32k` to keep `SpotDock_Main` above `Shell_TrayWnd`
  atomically inside `SetWindowPos`.
- **Hit-testing is kept alive at any brightness.** The layered surface fills its
  rounded bounds with `#01000000` *before* applying `_settings.Opacity` to the
  foreground content, so clicks and hover never fall through even at 20%
  brightness.

## Build

```
build.cmd
```

Or directly:

```
dotnet publish src/SpotDock/SpotDock.csproj -c Release -o artifacts/publish
```

Requires the .NET 11 SDK, Windows, and Visual Studio C++ Build Tools ("Desktop
development with C++") for NativeAOT native linking. For local testing without
C++ Build Tools, `build.cmd local` publishes a framework-dependent build to
`artifacts/local`.

## Installer and releases

`build/setup.iss` builds with Inno Setup 6 into a single exe (`SpotDock-Setup.exe`
under `artifacts/installer/`) containing the standalone NativeAOT `SpotDock.exe`
(no .NET runtime required). It installs into the user profile
(`PrivilegesRequired=lowest`) and does not ask for UAC.

Release: pushes to `main` trigger `.github/workflows/release.yml`, which
automatically runs unit tests, computes the next `vX.Y.Z` version (patch bump
from the latest `v*` tag, or jumping to `SpotDock.csproj`'s `<Version>` when
higher or when no tags exist), builds `SpotDock-Setup.exe` and `SpotDock.exe` on
a Windows runner, and publishes them to GitHub Releases. Raise `<Version>` in
`src/SpotDock/SpotDock.csproj` for minor or major jumps.

Installer pitfalls:

- **No `taskkill` in `[UninstallRun]`**: removing one copy killed the user's
  running widget. `CloseApplications=force` handles Setup/upgrades via Restart
  Manager, while Uninstall closes only the process whose full image path matches
  `{app}\SpotDock.exe` in `CurUninstallStepChanged` (`WM_CLOSE` with
  `TerminateProcess` fallback).
