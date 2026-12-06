using SpotDock;
using Xunit;

namespace SpotDock.Tests;

public sealed class SessionSnapshotCacheTests
{
    [Fact]
    public void Defaults_AreUnsetAndValidToShow()
    {
        var cache = new SessionSnapshotCache();

        Assert.False(cache.HasPlaybackState);
        Assert.False(cache.HasTimeline);
        Assert.Null(cache.Playback);
        Assert.Null(cache.Timeline);
        Assert.True(cache.HasSomethingToShow);
        Assert.False(cache.IsPlaying);

        var tl = cache.TryGetTimeline();
        Assert.NotNull(tl);
        Assert.Equal(TimeSpan.Zero, tl!.Value.Position);
        Assert.Equal(TimeSpan.Zero, tl.Value.Duration);
        Assert.False(tl.Value.IsPlaying);
    }

    [Fact]
    public void TrySeedPlayback_SucceedsOnceAndDoesNotOverwriteUpdatedOrSeededState()
    {
        var cache = new SessionSnapshotCache();

        Assert.True(cache.TrySeedPlayback(SessionSnapshotCache.PlaybackState.Paused));
        Assert.True(cache.HasPlaybackState);
        Assert.Equal(SessionSnapshotCache.PlaybackState.Paused, cache.Playback);

        Assert.False(cache.TrySeedPlayback(SessionSnapshotCache.PlaybackState.Playing));
        Assert.Equal(SessionSnapshotCache.PlaybackState.Paused, cache.Playback);

        var updatedFirst = new SessionSnapshotCache();
        updatedFirst.UpdatePlayback(SessionSnapshotCache.PlaybackState.Playing);
        Assert.False(updatedFirst.TrySeedPlayback(SessionSnapshotCache.PlaybackState.Stopped));
        Assert.Equal(SessionSnapshotCache.PlaybackState.Playing, updatedFirst.Playback);
    }

    [Fact]
    public void TrySeedTimeline_SucceedsOnceAndDoesNotOverwriteUpdatedOrSeededTimeline()
    {
        var cache = new SessionSnapshotCache();
        var t1 = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddSeconds(10);

        Assert.True(cache.TrySeedTimeline(TimeSpan.FromSeconds(15), TimeSpan.FromMinutes(3), t1));
        Assert.True(cache.HasTimeline);
        Assert.Equal(TimeSpan.FromSeconds(15), cache.Timeline!.Position);
        Assert.Equal(TimeSpan.FromMinutes(3), cache.Timeline.Duration);
        Assert.Equal(t1, cache.Timeline.PositionAtUtc);

        Assert.False(cache.TrySeedTimeline(TimeSpan.FromSeconds(45), TimeSpan.FromMinutes(4), t2));
        Assert.Equal(TimeSpan.FromSeconds(15), cache.Timeline.Position);

        var updatedFirst = new SessionSnapshotCache();
        updatedFirst.UpdateTimeline(TimeSpan.FromSeconds(30), TimeSpan.FromMinutes(5), t2);
        Assert.False(updatedFirst.TrySeedTimeline(TimeSpan.FromSeconds(1), TimeSpan.FromMinutes(2), t1));
        Assert.Equal(TimeSpan.FromSeconds(30), updatedFirst.Timeline!.Position);
    }

    [Fact]
    public void UpdateMethods_OverwriteSeededAndPreviousValues()
    {
        var cache = new SessionSnapshotCache();
        var t1 = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        var t2 = t1.AddSeconds(20);

        cache.TrySeedPlayback(SessionSnapshotCache.PlaybackState.Opened);
        cache.TrySeedTimeline(TimeSpan.FromSeconds(5), TimeSpan.FromMinutes(2), t1);

        cache.UpdatePlayback(SessionSnapshotCache.PlaybackState.Playing);
        cache.UpdateTimeline(TimeSpan.FromSeconds(25), TimeSpan.FromMinutes(4), t2);

        Assert.Equal(SessionSnapshotCache.PlaybackState.Playing, cache.Playback);
        Assert.True(cache.IsPlaying);
        var snapshot = cache.TryGetTimeline();
        Assert.NotNull(snapshot);
        Assert.Equal(TimeSpan.FromSeconds(25), snapshot!.Value.Position);
        Assert.Equal(TimeSpan.FromMinutes(4), snapshot.Value.Duration);
        Assert.True(snapshot.Value.IsPlaying);
        Assert.Equal(t2, snapshot.Value.PositionAtUtc);
    }

    [Theory]
    [InlineData(SessionSnapshotCache.PlaybackState.Playing, true, true, true)]
    [InlineData(SessionSnapshotCache.PlaybackState.Paused, true, false, true)]
    [InlineData(SessionSnapshotCache.PlaybackState.Opened, true, false, true)]
    [InlineData(SessionSnapshotCache.PlaybackState.Changing, true, false, true)]
    [InlineData(SessionSnapshotCache.PlaybackState.Unknown, true, false, true)]
    [InlineData(SessionSnapshotCache.PlaybackState.Stopped, false, false, false)]
    [InlineData(SessionSnapshotCache.PlaybackState.Closed, false, false, false)]
    public void PlaybackState_ControlsVisibilityAndTryGetTimeline(
        SessionSnapshotCache.PlaybackState state,
        bool expectedShow,
        bool expectedPlaying,
        bool expectedTimelineNonNull)
    {
        var cache = new SessionSnapshotCache();
        var ts = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        cache.UpdateTimeline(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(3), ts);
        cache.UpdatePlayback(state);

        Assert.Equal(expectedShow, cache.HasSomethingToShow);
        Assert.Equal(expectedPlaying, cache.IsPlaying);

        var tl = cache.TryGetTimeline();
        if (expectedTimelineNonNull)
        {
            Assert.NotNull(tl);
            Assert.Equal(TimeSpan.FromSeconds(10), tl!.Value.Position);
            Assert.Equal(TimeSpan.FromMinutes(3), tl.Value.Duration);
            Assert.Equal(expectedPlaying, tl.Value.IsPlaying);
            Assert.Equal(ts, tl.Value.PositionAtUtc);
        }
        else
        {
            Assert.Null(tl);
        }
    }

    [Fact]
    public async Task ConcurrentUpdatesAndReads_AlwaysObserveCoherentSnapshots()
    {
        var cache = new SessionSnapshotCache();
        var baseTime = new DateTime(2026, 12, 6, 12, 0, 0, DateTimeKind.Utc);
        cache.UpdatePlayback(SessionSnapshotCache.PlaybackState.Playing);
        cache.UpdateTimeline(TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(101), baseTime.AddSeconds(1));

        using var cts = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));

        var writer = Task.Run(() =>
        {
            for (int i = 1; !cts.IsCancellationRequested; i++)
            {
                int sec = (i % 500) + 1;
                cache.UpdateTimeline(
                    TimeSpan.FromSeconds(sec),
                    TimeSpan.FromSeconds(sec + 100),
                    baseTime.AddSeconds(sec));
                cache.UpdatePlayback(
                    (i & 1) == 0
                        ? SessionSnapshotCache.PlaybackState.Playing
                        : SessionSnapshotCache.PlaybackState.Paused);
            }
        });

        var readers = Enumerable.Range(0, 4).Select(_ => Task.Run(() =>
        {
            while (!cts.IsCancellationRequested)
            {
                var snap = cache.TryGetTimeline();
                if (snap is { } tl)
                {
                    Assert.Equal(tl.Position + TimeSpan.FromSeconds(100), tl.Duration);
                    Assert.Equal(baseTime + tl.Position, tl.PositionAtUtc);
                }
            }
        })).ToArray();

        await Task.WhenAll(readers.Prepend(writer));
    }
}
