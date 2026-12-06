namespace SpotDock;

/// <summary>
/// Lock-free per-session snapshot cache of SMTC playback state and timeline
/// properties.
///
/// Updated synchronously inside each session's serialized SHCore event
/// callbacks (and seeded at most once on session discovery), so off-callback
/// readers on WinRtThread or the UI thread never race with Windows's
/// lock-free updates to GlobalSystemMediaTransportControlsSessionImpl.
/// </summary>
public sealed class SessionSnapshotCache
{
    public enum PlaybackState
    {
        Unknown = 0,
        Closed = 1,
        Opened = 2,
        Changing = 3,
        Stopped = 4,
        Playing = 5,
        Paused = 6,
    }

    public sealed record TimelineSnapshot(
        TimeSpan Position,
        TimeSpan Duration,
        DateTime PositionAtUtc);

    private const int Unset = -1;

    private int _playbackState = Unset;
    private TimelineSnapshot? _timeline;

    public bool HasPlaybackState => Volatile.Read(ref _playbackState) != Unset;

    public bool HasTimeline => Volatile.Read(ref _timeline) != null;

    public PlaybackState? Playback
    {
        get
        {
            int raw = Volatile.Read(ref _playbackState);
            return raw == Unset ? null : (PlaybackState)raw;
        }
    }

    public TimelineSnapshot? Timeline => Volatile.Read(ref _timeline);

    public bool HasSomethingToShow =>
        Playback is not (PlaybackState.Stopped or PlaybackState.Closed);

    public bool IsPlaying => Playback == PlaybackState.Playing;

    public void UpdatePlayback(PlaybackState state) =>
        Volatile.Write(ref _playbackState, (int)state);

    public bool TrySeedPlayback(PlaybackState state) =>
        Interlocked.CompareExchange(ref _playbackState, (int)state, Unset) == Unset;

    public void UpdateTimeline(TimeSpan position, TimeSpan duration, DateTime positionAtUtc) =>
        Volatile.Write(ref _timeline, new TimelineSnapshot(position, duration, positionAtUtc));

    public bool TrySeedTimeline(TimeSpan position, TimeSpan duration, DateTime positionAtUtc) =>
        Interlocked.CompareExchange(
            ref _timeline,
            new TimelineSnapshot(position, duration, positionAtUtc),
            null) == null;

    public (TimeSpan Position, TimeSpan Duration, bool IsPlaying, DateTime PositionAtUtc)? TryGetTimeline()
    {
        if (!HasSomethingToShow) return null;
        var tl = Timeline;
        return (
            tl?.Position ?? TimeSpan.Zero,
            tl?.Duration ?? TimeSpan.Zero,
            IsPlaying,
            tl?.PositionAtUtc ?? DateTime.UtcNow);
    }
}
