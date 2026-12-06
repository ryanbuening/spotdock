using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace SpotDock;

/// <summary>
/// Reads the current Spotify track through the Windows media API (SMTC) for
/// Spotify Desktop (Win32 &amp; Microsoft Store) and Spotify Web PWAs. Other
/// players and non-Spotify browser sessions are ignored.
///
/// Every WinRT call goes through <see cref="WinRtThread"/> except playback and
/// timeline property reads, which are performed synchronously inside each
/// session's serialized SHCore event callbacks into <see cref="SessionSnapshotCache"/>
/// (see AGENTS.md for why off-callback GetTimelineProperties/GetPlaybackInfo
/// races inside Windows.Media.MediaControl.dll).
/// </summary>
public sealed class MediaService
{
    /// <summary>One shared SMTC reader per process.</summary>
    public static MediaService Shared { get; } = new();

    private sealed class WatchedSession
    {
        public GlobalSystemMediaTransportControlsSession Session { get; }
        public string? SourceAppId { get; }
        public SessionSnapshotCache Cache { get; } = new();
        public TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs>? PlaybackHandler;
        public TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs>? TimelineHandler;
        public TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs>? MediaHandler;
        public int Unsubscribed;

        public WatchedSession(GlobalSystemMediaTransportControlsSession session, string? sourceAppId)
        {
            Session = session;
            SourceAppId = sourceAppId;
        }
    }

    private GlobalSystemMediaTransportControlsSessionManager? _manager;
    private volatile WatchedSession? _sessionEntry;
    private Task? _init;

    /// <summary>Fired (on a background thread) when the track or the state changes.</summary>
    public event Action? Changed;

    /// <summary>Fired only when position/duration change - happens every few
    /// seconds, so the handler has to stay light.</summary>
    public event Action? TimelineChanged;

    public Task InitializeAsync() => _init ??= InitializeOnceAsync();

    private async Task InitializeOnceAsync()
    {
        // When starting with Windows, WinRT may not be ready yet - a transient
        // failure here left the widget with no track for the WHOLE session.
        // Retry with backoff (4s->64s, ~2 min) before giving up for good.
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                _manager = await WinRtThread.Run(() => WinRtThread.Await(
                    GlobalSystemMediaTransportControlsSessionManager.RequestAsync(), 10000));
                if (_manager != null) break;
                throw new TimeoutException("RequestAsync did not complete in 10s.");
            }
            catch (Exception ex)
            {
                if (attempt >= 5)
                {
                    // No media session API (N editions without the Media Feature
                    // Pack, broken WinRT) - leave a trace for the report
                    Diag.Once("smtc-init", "Media session API unavailable (this is why nothing shows as playing): " + ex.Message);
                    return;
                }
                await Task.Delay(TimeSpan.FromSeconds(4 << attempt));
            }
        }

        await WinRtThread.Run(() =>
        {
            // The callbacks arrive on RPC threads, so they only queue the work -
            // reading sessions from there is what used to scatter WinRT objects
            // across transient apartments
            _manager!.SessionsChanged += (_, _) => WinRtThread.Post(PickSession);
            // Without this a change of the "current" session went unnoticed:
            // the session list did not change (the tab/player was already
            // open), SessionsChanged stayed silent, and the widget stayed
            // bound to the previous session
            _manager.CurrentSessionChanged += (_, _) => WinRtThread.Post(PickSession);
            PickSession();
        });
    }

    /// <summary>Unsubscribes everything - without this a closed window stayed
    /// pinned in memory by the WinRT events and kept processing sessions.</summary>
    public void Shutdown()
    {
        // Short wait: this runs while the app is closing, and a session that
        // hangs must not hold the exit back
        try
        {
            WinRtThread.Run(() =>
            {
                var current = SwapSessionEntry(null);
                UnwatchAll();
                if (current != null)
                    UnsubscribeEntry(current);
            }).Wait(1500);
        }
        catch { }
    }

    /// <summary>Puts a new session entry in place and hands back the old one.
    /// Only ever called on the WinRT thread, and that is what serializes the
    /// swaps: two bursts of session events used to interleave and either
    /// duplicate subscriptions or leave handlers pinned to a dead session.</summary>
    private WatchedSession? SwapSessionEntry(WatchedSession? next)
    {
        var old = _sessionEntry;
        _sessionEntry = next;
        return old;
    }

    private static void UnsubscribeMedia(WatchedSession? entry)
    {
        if (entry == null) return;
        var handler = entry.MediaHandler;
        entry.MediaHandler = null;
        if (handler != null)
        {
            try { entry.Session.MediaPropertiesChanged -= handler; } catch { }
        }
    }

    private static void UnsubscribeEntry(WatchedSession? entry)
    {
        if (entry == null) return;
        Volatile.Write(ref entry.Unsubscribed, 1);

        var playback = entry.PlaybackHandler;
        entry.PlaybackHandler = null;
        if (playback != null)
        {
            try { entry.Session.PlaybackInfoChanged -= playback; } catch { }
        }

        var timeline = entry.TimelineHandler;
        entry.TimelineHandler = null;
        if (timeline != null)
        {
            try { entry.Session.TimelinePropertiesChanged -= timeline; } catch { }
        }

        UnsubscribeMedia(entry);
    }

    /// <summary>
    /// The sessions whose state we watch. We must watch ALL of them, not just
    /// the one being shown.
    ///
    /// A stopped player does not make it into the selection (see
    /// HasSomethingToShow), and it used to have no subscription at all. When
    /// Play is pressed in it, the session list does not change - so
    /// SessionsChanged will not fire, and there is no way to learn that
    /// playback started. That is exactly how the widget missed AIMP starting
    /// and kept showing the browser tab.
    /// </summary>
    private readonly List<WatchedSession> _watched = new();

    private void Rewatch(IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions)
    {
        for (int i = _watched.Count - 1; i >= 0; i--)
        {
            var old = _watched[i];
            if (sessions.Contains(old.Session)) continue;
            UnsubscribeEntry(old);
            _watched.RemoveAt(i);
        }
        foreach (var s in sessions)
        {
            if (_watched.Any(w => Equals(w.Session, s))) continue;

            var entry = new WatchedSession(s, ReadSourceAppId(s));
            entry.PlaybackHandler = (sender, _) => OnWatchedPlaybackInfoChanged(entry, sender);
            entry.TimelineHandler = (sender, _) => OnWatchedTimelineChanged(entry, sender);

            try { s.PlaybackInfoChanged += entry.PlaybackHandler; }
            catch { entry.PlaybackHandler = null; }

            try { s.TimelinePropertiesChanged += entry.TimelineHandler; }
            catch { entry.TimelineHandler = null; }

            if (!entry.Cache.HasPlaybackState)
                TrySeedPlayback(entry, s);

            _watched.Add(entry);
        }
    }

    private void UnwatchAll()
    {
        foreach (var entry in _watched)
            UnsubscribeEntry(entry);
        _watched.Clear();
    }

    /// <summary>
    /// The libraries that implement the media session. They must be kept in
    /// memory.
    ///
    /// A WinRT object's method table is a COPY of pointers into that library's
    /// code. COM is free to unload the library as soon as no references to its
    /// objects remain, while the .NET-side reference lives until garbage
    /// collection and is released afterwards, in the finalizer - already
    /// pointing into the unloaded image. That is what crashed the process with
    /// an AccessViolation in WinRT.IObjectReference.Finalize() (a known CsWinRT
    /// defect, issue 337). The unloading moment depends on whether players are
    /// still present in the system, so it crashed at different times of day and
    /// never reproduced on the bench.
    ///
    /// The first library is the Windows.Media.Control implementation itself,
    /// the second is the marshaling stub: a session from another process comes
    /// through it, and the method tables of such objects live there.
    /// </summary>
    private static readonly string[] MediaModules =
        { "Windows.Media.MediaControl.dll", "OneCoreUAPCommonProxyStub.dll" };

    private static readonly HashSet<string> PinnedModules = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Pins these libraries in memory. Called on every session
    /// selection rather than once: the marshaling stub is only loaded together
    /// with the first session from another process, which may not exist at
    /// startup.</summary>
    private static void PinMediaModules()
    {
        foreach (var name in MediaModules)
        {
            if (PinnedModules.Contains(name)) continue;
            try
            {
                // The library is not loaded yet - no problem, try next time:
                // there is no point loading it deliberately just to pin it
                if (Interop.GetModuleHandleEx(Interop.GET_MODULE_HANDLE_EX_FLAG_PIN, name, out _))
                {
                    PinnedModules.Add(name);
                    // One line per run: it shows that the unload protection is
                    // in place, and by what point
                    Diag.Log($"Pinned {name} in memory (so its vtables stay valid for the finalizer).");
                }
            }
            catch (Exception ex)
            {
                PinnedModules.Add(name); // do not try a second time
                Diag.Once("pin-module", $"Pinning {name} in memory failed: {ex.Message}");
            }
        }
    }

    private static SessionSnapshotCache.PlaybackState MapPlaybackStatus(
        GlobalSystemMediaTransportControlsSessionPlaybackStatus? status) => status switch
    {
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed => SessionSnapshotCache.PlaybackState.Closed,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened => SessionSnapshotCache.PlaybackState.Opened,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing => SessionSnapshotCache.PlaybackState.Changing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped => SessionSnapshotCache.PlaybackState.Stopped,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing => SessionSnapshotCache.PlaybackState.Playing,
        GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused => SessionSnapshotCache.PlaybackState.Paused,
        _ => SessionSnapshotCache.PlaybackState.Unknown,
    };

    private static void TrySeedPlayback(
        WatchedSession entry, GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var pi = session.GetPlaybackInfo();
            if (pi != null)
                entry.Cache.TrySeedPlayback(MapPlaybackStatus(pi.PlaybackStatus));
        }
        catch { }
    }

    private static void TrySeedTimeline(
        WatchedSession entry, GlobalSystemMediaTransportControlsSession session)
    {
        try
        {
            var tl = session.GetTimelineProperties();
            if (tl != null)
                entry.Cache.TrySeedTimeline(
                    tl.Position, tl.EndTime - tl.StartTime, tl.LastUpdatedTime.UtcDateTime);
        }
        catch { }
    }

    private static bool IsSpotifySession(GlobalSystemMediaTransportControlsSession session) =>
        SpotifySessionMatcher.IsSpotifyAppId(ReadSourceAppId(session));

    private void PickSession()
    {
        if (_manager == null) return;
        PinMediaModules();

        // Spotify desktop (classic installer & Microsoft Store) and Spotify Web
        // PWAs only; other SMTC players and browser tabs are ignored.
        WatchedSession? chosen = null;
        try
        {
            var all = _manager.GetSessions();
            var spotify = all.Where(IsSpotifySession).ToList();
            // Watch all Spotify sessions (including Stopped) so pressing Play
            // wakes us up without needing SessionsChanged to fire.
            Rewatch(spotify);
            // Finished sessions do not go into the selection - see
            // HasSomethingToShow
            chosen = _watched.FirstOrDefault(w => w.Cache.HasSomethingToShow && w.Cache.IsPlaying)
                     ?? _watched.FirstOrDefault(w => w.Cache.HasSomethingToShow);
        }
        catch (Exception ex)
        {
            Diag.Once("get-sessions", "Reading media sessions failed: " + ex.Message);
        }

        if (ReferenceEquals(_sessionEntry, chosen))
        {
            if (chosen == null) Changed?.Invoke();
            return;
        }

        UnsubscribeMedia(SwapSessionEntry(chosen));
        // Read once, here: the AUMID is needed by the UI thread (a click on the
        // title looks for the source window), and it must not touch WinRT
        _sourceAppId = chosen?.SourceAppId;
        if (chosen != null)
        {
            chosen.MediaHandler = (sender, _) => OnActiveMediaPropertiesChanged(chosen, sender);
            try { chosen.Session.MediaPropertiesChanged += chosen.MediaHandler; }
            catch { chosen.MediaHandler = null; }

            if (!chosen.Cache.HasTimeline)
                TrySeedTimeline(chosen, chosen.Session);
        }

        Changed?.Invoke();
    }

    private static string? ReadSourceAppId(GlobalSystemMediaTransportControlsSession? session)
    {
        try { return session?.SourceAppUserModelId; }
        catch { return null; }
    }

    private void OnActiveMediaPropertiesChanged(
        WatchedSession entry, GlobalSystemMediaTransportControlsSession sender)
    {
        try
        {
            if (Volatile.Read(ref entry.Unsubscribed) != 0) return;

            if (!entry.Cache.HasPlaybackState)
                TrySeedPlayback(entry, sender);
            if (!entry.Cache.HasTimeline)
                TrySeedTimeline(entry, sender);

            if (Volatile.Read(ref entry.Unsubscribed) == 0 && ReferenceEquals(_sessionEntry, entry))
                Changed?.Invoke();
        }
        catch { }
    }

    /// <summary>The state changed in any of the sessions - the choice has to
    /// be recomputed. The one being shown may have finished and become Stopped,
    /// while a stopped one may have started playing; the session list does not
    /// change, so SessionsChanged will not fire.</summary>
    private void OnWatchedPlaybackInfoChanged(
        WatchedSession entry, GlobalSystemMediaTransportControlsSession sender)
    {
        try
        {
            if (Volatile.Read(ref entry.Unsubscribed) != 0) return;

            var pi = sender.GetPlaybackInfo();
            if (pi != null)
                entry.Cache.UpdatePlayback(MapPlaybackStatus(pi.PlaybackStatus));

            if (!entry.Cache.HasTimeline)
                TrySeedTimeline(entry, sender);

            if (Volatile.Read(ref entry.Unsubscribed) != 0) return;
            WinRtThread.Post(PickSession);
            if (ReferenceEquals(_sessionEntry, entry))
                Changed?.Invoke();
        }
        catch { }
    }

    private void OnWatchedTimelineChanged(
        WatchedSession entry, GlobalSystemMediaTransportControlsSession sender)
    {
        try
        {
            if (Volatile.Read(ref entry.Unsubscribed) != 0) return;

            var tl = sender.GetTimelineProperties();
            if (tl != null)
                entry.Cache.UpdateTimeline(
                    tl.Position, tl.EndTime - tl.StartTime, tl.LastUpdatedTime.UtcDateTime);

            if (!entry.Cache.HasPlaybackState)
                TrySeedPlayback(entry, sender);

            if (Volatile.Read(ref entry.Unsubscribed) == 0 && ReferenceEquals(_sessionEntry, entry))
                TimelineChanged?.Invoke();
        }
        catch { }
    }

    private volatile string? _sourceAppId;

    /// <summary>The application identifier of the current session (AUMID). It
    /// is used to find the source window and reveal it on click. The value is
    /// captured when the session is chosen: it has no reason to change, and
    /// reading it on demand would mean calling WinRT from the UI thread.</summary>
    public string? SourceAppId => _sourceAppId;

    public bool FocusCurrentSource(string? trackTitle = null)
    {
        string appId = _sourceAppId ?? "";
        Diag.Log($"Focus source: appId='{appId}'");
        try { return SourceActivator.Activate(appId, trackTitle); }
        catch { return false; }
    }

    /// <summary>Quick timeline read from the cached snapshot (no WinRT call).</summary>
    public (TimeSpan Position, TimeSpan Duration, bool IsPlaying, DateTime PositionAtUtc)? GetTimeline() =>
        _sessionEntry?.Cache.TryGetTimeline();

    public async Task<TrackInfo?> GetTrackAsync()
    {
        var entry = _sessionEntry;
        if (entry == null || !entry.Cache.HasSomethingToShow) return null;
        return await WinRtThread.Run(() =>
        {
            try
            {
                if (!entry.Cache.HasSomethingToShow)
                    return null;

                var props = WinRtThread.Await(entry.Session.TryGetMediaPropertiesAsync());
                if (entry.Cache.TryGetTimeline() is not { } snapshot)
                    return null;

                return new TrackInfo(props?.Title ?? "", props?.Artist ?? "", snapshot.IsPlaying,
                    snapshot.Position, snapshot.Duration, snapshot.PositionAtUtc);
            }
            catch (Exception ex)
            {
                Diag.Once("get-track", "Reading track from the Spotify session failed: " + ex.Message);
                return null;
            }
        });
    }

    public async Task<byte[]?> GetThumbnailAsync()
    {
        var s = _sessionEntry?.Session;
        if (s == null) return null;
        return await WinRtThread.Run(() =>
        {
            try
            {
                var props = WinRtThread.Await(s.TryGetMediaPropertiesAsync());
                if (props?.Thumbnail == null) return null;

                using var stream = WinRtThread.Await(props.Thumbnail.OpenReadAsync(), 5000);
                if (stream == null || stream.Size == 0) return null;

                var bytes = new byte[stream.Size];
                using var reader = new DataReader(stream.GetInputStreamAt(0));
                WinRtThread.AwaitAny(reader.LoadAsync((uint)stream.Size).AsTask(), 5000);
                reader.ReadBytes(bytes);
                return bytes;
            }
            catch
            {
                return null;
            }
        });
    }

    /// <summary>A command for the current session, on the WinRT thread.
    /// Failures are swallowed by design: a player that has just closed is the
    /// normal case here, not an error worth reporting.</summary>
    private Task Command(Action<GlobalSystemMediaTransportControlsSession> action)
    {
        var s = _sessionEntry?.Session;
        if (s == null) return Task.CompletedTask;
        return WinRtThread.Run(() => { try { action(s); } catch { } });
    }

    public Task TogglePlayPauseAsync() =>
        Command(s => WinRtThread.AwaitAny(s.TryTogglePlayPauseAsync().AsTask()));

    public Task NextAsync() =>
        Command(s => WinRtThread.AwaitAny(s.TrySkipNextAsync().AsTask()));

    public Task PreviousAsync() =>
        Command(s => WinRtThread.AwaitAny(s.TrySkipPreviousAsync().AsTask()));

    public Task SeekAsync(TimeSpan position) =>
        Command(s => WinRtThread.AwaitAny(s.TryChangePlaybackPositionAsync(position.Ticks).AsTask()));
}
