using SpotDock;
using Xunit;

namespace SpotDock.Tests;

public sealed class FullscreenStateTrackerTests
{
    private static readonly DateTime T0 = new(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void TransientFullscreenSpike_DoesNotHideWidget()
    {
        var tracker = new FullscreenStateTracker();

        // Foreground hook invalidates and catches a transient startup/maximize frame
        tracker.Invalidate();
        Assert.True(tracker.TryBeginQuery(T0, out int seq1));
        var (changed1, recheck1) = tracker.CompleteQuery(detected: true, T0.AddMilliseconds(5), seq1);
        Assert.False(changed1);
        Assert.False(recheck1);
        Assert.False(tracker.IsFullscreen);
        Assert.True(tracker.IsPendingEnter);

        // Next timer tick (~200 ms later) re-queries quickly because confirmation is pending
        Assert.True(tracker.TryBeginQuery(T0.AddMilliseconds(200), out int seq2));
        var (changed2, recheck2) = tracker.CompleteQuery(detected: false, T0.AddMilliseconds(205), seq2);
        Assert.False(changed2);
        Assert.False(recheck2);
        Assert.False(tracker.IsFullscreen);
        Assert.False(tracker.IsPendingEnter);
    }

    [Fact]
    public void SustainedFullscreen_ConfirmsAfterEnterDuration_AndExitsImmediately()
    {
        var tracker = new FullscreenStateTracker();

        Assert.True(tracker.TryBeginQuery(T0, out int seq1));
        var (changed1, _) = tracker.CompleteQuery(detected: true, T0, seq1);
        Assert.False(changed1);
        Assert.False(tracker.IsFullscreen);

        // Too early for pending re-poll (< 180 ms)
        Assert.False(tracker.TryBeginQuery(T0.AddMilliseconds(100), out _));

        // Second confirmation at 200 ms: still below 400 ms confirmation threshold
        Assert.True(tracker.TryBeginQuery(T0.AddMilliseconds(200), out int seq2));
        var (changed2, _) = tracker.CompleteQuery(detected: true, T0.AddMilliseconds(200), seq2);
        Assert.False(changed2);
        Assert.False(tracker.IsFullscreen);

        // Third confirmation at 400 ms: enters fullscreen
        Assert.True(tracker.TryBeginQuery(T0.AddMilliseconds(400), out int seq3));
        var (changed3, _) = tracker.CompleteQuery(detected: true, T0.AddMilliseconds(400), seq3);
        Assert.True(changed3);
        Assert.True(tracker.IsFullscreen);
        Assert.False(tracker.IsPendingEnter);

        // Steady-state polling throttles back to 1 s
        Assert.False(tracker.TryBeginQuery(T0.AddMilliseconds(900), out _));

        // Exiting fullscreen is immediate with zero debounce
        tracker.Invalidate();
        Assert.True(tracker.TryBeginQuery(T0.AddMilliseconds(950), out int seq4));
        var (changed4, _) = tracker.CompleteQuery(detected: false, T0.AddMilliseconds(955), seq4);
        Assert.True(changed4);
        Assert.False(tracker.IsFullscreen);
    }

    [Fact]
    public void InvalidationDuringInFlightQuery_TriggersImmediateRecheckAndNeverCommitsStaleEnter()
    {
        var tracker = new FullscreenStateTracker();

        // Start pending fullscreen at T0
        Assert.True(tracker.TryBeginQuery(T0, out int seq1));
        tracker.CompleteQuery(detected: true, T0, seq1);

        // Confirming query starts at 400 ms, but a foreground change arrives while it is in flight
        Assert.True(tracker.TryBeginQuery(T0.AddMilliseconds(400), out int seq2));
        tracker.Invalidate();

        // In-flight query finishes with stale detected=true: must NOT commit fullscreen, must request recheck
        var (changed, needsRecheck) = tracker.CompleteQuery(detected: true, T0.AddMilliseconds(420), seq2);
        Assert.False(changed);
        Assert.True(needsRecheck);
        Assert.False(tracker.IsFullscreen);

        // Caller immediately starts fresh query without waiting for the 1 s cache
        Assert.True(tracker.TryBeginQuery(T0.AddMilliseconds(421), out int seq3));
        var (changedFresh, recheckFresh) = tracker.CompleteQuery(detected: false, T0.AddMilliseconds(425), seq3);
        Assert.False(changedFresh);
        Assert.False(recheckFresh);
        Assert.False(tracker.IsFullscreen);
        Assert.False(tracker.IsPendingEnter);
    }

    [Fact]
    public void ConcurrentTryBeginQuery_IsRejectedWhileRunning()
    {
        var tracker = new FullscreenStateTracker();

        Assert.True(tracker.TryBeginQuery(T0, out int seq1));
        tracker.Invalidate();
        Assert.False(tracker.TryBeginQuery(T0.AddMilliseconds(10), out _));

        var (_, needsRecheck) = tracker.CompleteQuery(detected: false, T0.AddMilliseconds(20), seq1);
        Assert.True(needsRecheck);
        Assert.True(tracker.TryBeginQuery(T0.AddMilliseconds(21), out _));
    }

    [Fact]
    public void StalePendingEnterAfterLongGap_RestartsConfirmationWindow()
    {
        var tracker = new FullscreenStateTracker();

        // Initial detection right before polling paused (e.g., Spotify stopped or system slept)
        Assert.True(tracker.TryBeginQuery(T0, out int seq1));
        tracker.CompleteQuery(detected: true, T0, seq1);
        Assert.True(tracker.IsPendingEnter);

        // Polling resumes 10 seconds later with a single transient detection: must NOT immediately hide
        var resumedAt = T0.AddSeconds(10);
        Assert.True(tracker.TryBeginQuery(resumedAt, out int seq2));
        var (changed, _) = tracker.CompleteQuery(detected: true, resumedAt, seq2);
        Assert.False(changed);
        Assert.False(tracker.IsFullscreen);
        Assert.True(tracker.IsPendingEnter);
    }
}
