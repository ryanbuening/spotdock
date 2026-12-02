using SpotDock;
using Xunit;

namespace SpotDock.Tests;

public sealed class TextFadeTransitionTests
{
    [Fact]
    public void NormalTransition_FadesOutSwapsAtZeroAndFadesIn()
    {
        var fade = new TextFadeTransition("Track A");

        Assert.False(fade.TransitionTo("Track B", nowMs: 1000));
        Assert.True(fade.IsAnimating);
        Assert.True(fade.IsFadingOut);
        Assert.Equal("Track A", fade.DisplayedText);
        Assert.Equal(1f, fade.Opacity);

        // Midpoint of 90ms fade-out
        var (changed1, swapped1) = fade.Step(1045);
        Assert.True(changed1);
        Assert.False(swapped1);
        Assert.Equal("Track A", fade.DisplayedText);
        Assert.InRange(fade.Opacity, 0.49f, 0.51f);

        // End of fade-out -> swaps to Track B at opacity 0 and enters fade-in
        var (changed2, swapped2) = fade.Step(1090);
        Assert.True(changed2);
        Assert.True(swapped2);
        Assert.Equal("Track B", fade.DisplayedText);
        Assert.Equal(0f, fade.Opacity);
        Assert.True(fade.IsAnimating);
        Assert.False(fade.IsFadingOut);

        // Midpoint of 140ms ease-out cubic fade-in (t = 0.5 => 1 - 0.5^3 = 0.875)
        var (changed3, swapped3) = fade.Step(1160);
        Assert.True(changed3);
        Assert.False(swapped3);
        Assert.Equal("Track B", fade.DisplayedText);
        Assert.InRange(fade.Opacity, 0.87f, 0.88f);

        // End of fade-in -> settled at opacity 1
        var (changed4, swapped4) = fade.Step(1230);
        Assert.True(changed4);
        Assert.False(swapped4);
        Assert.Equal("Track B", fade.DisplayedText);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);

        // Subsequent step is a no-op
        var (changed5, swapped5) = fade.Step(1300);
        Assert.False(changed5);
        Assert.False(swapped5);
    }

    [Fact]
    public void UnchangedText_DoesNotStartAnimation()
    {
        var fade = new TextFadeTransition("Same Artist");

        Assert.False(fade.TransitionTo("Same Artist", nowMs: 1000));
        Assert.False(fade.IsAnimating);
        Assert.Equal("Same Artist", fade.DisplayedText);
        Assert.Equal(1f, fade.Opacity);
    }

    [Fact]
    public void RapidSkipMidFadeOut_CoalescesAndSwapsDirectlyToLatestTarget()
    {
        var fade = new TextFadeTransition("Track A");

        fade.TransitionTo("Track B", nowMs: 1000);
        fade.Step(1045); // Opacity ~0.5
        float midOpacity = fade.Opacity;

        // Track C arrives mid-fade-out: should NOT reset opacity or restart fade-out
        Assert.False(fade.TransitionTo("Track C", nowMs: 1045));
        Assert.True(fade.IsFadingOut);
        Assert.Equal("Track A", fade.DisplayedText);
        Assert.InRange(fade.Opacity, midOpacity - 0.01f, midOpacity + 0.01f);

        // Duplicate event for Track C also leaves schedule intact
        Assert.False(fade.TransitionTo("Track C", nowMs: 1060));

        // Original 90ms fade-out completes at 1090 and swaps directly to Track C
        var (changed, swapped) = fade.Step(1090);
        Assert.True(changed);
        Assert.True(swapped);
        Assert.Equal("Track C", fade.DisplayedText);
        Assert.Equal(0f, fade.Opacity);
    }

    [Fact]
    public void ReturningToDisplayedTextMidFadeOut_ReversesSmoothlyBackToFullOpacity()
    {
        var fade = new TextFadeTransition("Track A");

        fade.TransitionTo("Track B", nowMs: 1000);
        fade.Step(1045); // Opacity = 0.5

        // User skips back to Track A before fade-out finishes
        Assert.False(fade.TransitionTo("Track A", nowMs: 1045));
        Assert.True(fade.IsAnimating);
        Assert.False(fade.IsFadingOut);
        Assert.Equal("Track A", fade.DisplayedText);
        Assert.InRange(fade.Opacity, 0.49f, 0.51f);

        // Scaled fade-in duration is 140 * (1 - 0.5) = 70ms -> completes at 1115
        fade.Step(1080);
        Assert.True(fade.Opacity > 0.5f);
        Assert.True(fade.Opacity < 1f);

        fade.Step(1115);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);
        Assert.Equal("Track A", fade.DisplayedText);
    }

    [Fact]
    public void NewTrackMidFadeIn_ReversesSmoothlyFromCurrentOpacityThenSwaps()
    {
        var fade = new TextFadeTransition("Track A");

        fade.TransitionTo("Track B", nowMs: 1000);
        fade.Step(1090); // Swaps to Track B, starts fading in

        // Halfway through fade-in: opacity is ~0.875
        fade.Step(1160);
        float beforeReverse = fade.Opacity;
        Assert.InRange(beforeReverse, 0.87f, 0.88f);

        // Track C arrives mid-fade-in -> reverses to FadingOut from current opacity
        Assert.False(fade.TransitionTo("Track C", nowMs: 1160));
        Assert.True(fade.IsFadingOut);
        Assert.Equal("Track B", fade.DisplayedText);
        Assert.InRange(fade.Opacity, beforeReverse - 0.01f, beforeReverse + 0.01f);

        // Scaled fade-out duration is ~90 * 0.875 = 78.75ms -> swaps by 1239ms
        fade.Step(1200);
        Assert.Equal("Track B", fade.DisplayedText);
        Assert.True(fade.Opacity < beforeReverse && fade.Opacity > 0f);

        var (changed, swapped) = fade.Step(1240);
        Assert.True(changed);
        Assert.True(swapped);
        Assert.Equal("Track C", fade.DisplayedText);
        Assert.Equal(0f, fade.Opacity);

        fade.Step(1380);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);
    }

    [Fact]
    public void EmptyToNonEmpty_SkipsFadeOutAndFadesDirectlyIn()
    {
        var fade = new TextFadeTransition("");

        Assert.True(fade.TransitionTo("Artist", nowMs: 1000));
        Assert.Equal("Artist", fade.DisplayedText);
        Assert.Equal(0f, fade.Opacity);
        Assert.True(fade.IsAnimating);
        Assert.False(fade.IsFadingOut);

        fade.Step(1140);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);
    }

    [Fact]
    public void NonEmptyToEmpty_FadesOutThenSettlesIdleWithoutFadeIn()
    {
        var fade = new TextFadeTransition("Artist");

        Assert.False(fade.TransitionTo("", nowMs: 1000));
        Assert.True(fade.IsFadingOut);

        var (changed, swapped) = fade.Step(1090);
        Assert.True(changed);
        Assert.True(swapped);
        Assert.Equal("", fade.DisplayedText);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);
    }

    [Fact]
    public void SetImmediateAndFinishImmediate_SnapToTargetAtFullOpacity()
    {
        var fade = new TextFadeTransition("Track A");
        fade.TransitionTo("Track B", nowMs: 1000);
        fade.Step(1045);

        Assert.True(fade.FinishImmediate());
        Assert.Equal("Track B", fade.DisplayedText);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);

        fade.TransitionTo("Track C", nowMs: 2000);
        fade.Step(2030);
        Assert.True(fade.SetImmediate("Idle"));
        Assert.Equal("Idle", fade.DisplayedText);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);
    }

    [Fact]
    public void TransitionAfterFadeOutElapsedBeforeStep_SwapsDirectlyToNewestTarget()
    {
        var fade = new TextFadeTransition("Track A");
        fade.TransitionTo("Track B", nowMs: 1000);

        // No Step() ran; Track C arrives after the 90ms fade-out already elapsed
        Assert.True(fade.TransitionTo("Track C", nowMs: 1120));
        Assert.Equal("Track C", fade.DisplayedText);
        Assert.Equal(0f, fade.Opacity);
        Assert.True(fade.IsAnimating);
        Assert.False(fade.IsFadingOut);

        fade.Step(1260);
        Assert.Equal(1f, fade.Opacity);
        Assert.False(fade.IsAnimating);
    }
}
