namespace SpotDock;

/// <summary>
/// Per-line sequential fade-out -> swap -> fade-in state machine for track metadata text.
/// </summary>
internal sealed class TextFadeTransition
{
    public const double DefaultFadeOutMs = 90.0;
    public const double DefaultFadeInMs = 140.0;

    private enum Phase { Idle, FadingOut, FadingIn }

    private readonly double _fadeOutMs;
    private readonly double _fadeInMs;

    private Phase _phase = Phase.Idle;
    private string? _pendingText;
    private float _fromOpacity = 1f;
    private long _phaseStartMs;
    private double _phaseDurationMs;

    public string DisplayedText { get; private set; }
    public float Opacity { get; private set; } = 1f;
    public bool IsAnimating => _phase != Phase.Idle;
    public bool IsFadingOut => _phase == Phase.FadingOut;

    public TextFadeTransition(
        string initialText = "",
        double fadeOutMs = DefaultFadeOutMs,
        double fadeInMs = DefaultFadeInMs)
    {
        DisplayedText = initialText ?? "";
        _fadeOutMs = Math.Max(1.0, fadeOutMs);
        _fadeInMs = Math.Max(1.0, fadeInMs);
    }

    /// <summary>
    /// Sets the displayed text immediately at full opacity and cancels any in-flight fade.
    /// Returns true if <see cref="DisplayedText"/> changed.
    /// </summary>
    public bool SetImmediate(string? text)
    {
        string normalized = text ?? "";
        bool changed = !string.Equals(DisplayedText, normalized, StringComparison.Ordinal);
        DisplayedText = normalized;
        _pendingText = null;
        _phase = Phase.Idle;
        Opacity = 1f;
        return changed;
    }

    /// <summary>
    /// Completes any in-flight transition immediately at full opacity (e.g., when the window hides).
    /// Returns true if <see cref="DisplayedText"/> changed.
    /// </summary>
    public bool FinishImmediate()
    {
        if (_phase == Phase.Idle) return false;
        bool swapped = false;
        if (_pendingText is not null)
        {
            swapped = !string.Equals(DisplayedText, _pendingText, StringComparison.Ordinal);
            DisplayedText = _pendingText;
            _pendingText = null;
        }
        _phase = Phase.Idle;
        Opacity = 1f;
        return swapped;
    }

    /// <summary>
    /// Begins or updates a transition toward <paramref name="nextText"/>.
    /// Returns true if <see cref="DisplayedText"/> swapped immediately.
    /// </summary>
    public bool TransitionTo(string? nextText, long nowMs)
    {
        string target = nextText ?? "";

        if (_phase == Phase.FadingOut)
        {
            double t = ComputeProgress(nowMs);
            if (t >= 1.0)
            {
                // Fade-out already reached 0: swap directly to the latest target.
                bool swapped = !string.Equals(DisplayedText, target, StringComparison.Ordinal);
                DisplayedText = target;
                _pendingText = null;
                StartFadeInOrIdle(fromOpacity: 0f, nowMs);
                return swapped;
            }

            Opacity = _fromOpacity * (1f - (float)t);

            if (string.Equals(target, DisplayedText, StringComparison.Ordinal))
            {
                // Returning to the text currently on screen: reverse smoothly back to 1.
                _pendingText = null;
                StartFadeInOrIdle(fromOpacity: Opacity, nowMs);
                return false;
            }

            // Rapid skip mid-fade-out: keep fading smoothly and swap straight to the newest target.
            _pendingText = target;
            return false;
        }

        if (_phase == Phase.FadingIn)
        {
            double t = ComputeProgress(nowMs);
            if (t >= 1.0)
            {
                Opacity = 1f;
                _phase = Phase.Idle;
                // Fall through to Idle handling below.
            }
            else
            {
                double e = 1.0 - Math.Pow(1.0 - t, 3);
                Opacity = _fromOpacity + (1f - _fromOpacity) * (float)e;

                if (string.Equals(target, DisplayedText, StringComparison.Ordinal))
                    return false;

                if (Opacity <= 0.001f)
                {
                    // Still invisible at the start of fade-in: swap immediately without an extra fade-out.
                    DisplayedText = target;
                    _pendingText = null;
                    StartFadeInOrIdle(fromOpacity: 0f, nowMs);
                    return true;
                }

                // Reverse smoothly from current opacity down to 0, then swap to target.
                StartFadeOut(target, fromOpacity: Opacity, nowMs);
                return false;
            }
        }

        // Phase.Idle
        if (string.Equals(target, DisplayedText, StringComparison.Ordinal))
            return false;

        if (string.IsNullOrEmpty(DisplayedText))
        {
            // Nothing visible to fade out: swap immediately and fade the new text in.
            DisplayedText = target;
            _pendingText = null;
            StartFadeInOrIdle(fromOpacity: 0f, nowMs);
            return true;
        }

        StartFadeOut(target, fromOpacity: 1f, nowMs);
        return false;
    }

    /// <summary>
    /// Advances the transition to <paramref name="nowMs"/>.
    /// </summary>
    public (bool Changed, bool Swapped) Step(long nowMs)
    {
        if (_phase == Phase.Idle)
            return (false, false);

        if (_phase == Phase.FadingOut)
        {
            double t = ComputeProgress(nowMs);
            if (t < 1.0)
            {
                Opacity = _fromOpacity * (1f - (float)t);
                return (true, false);
            }

            string next = _pendingText ?? "";
            bool swapped = !string.Equals(DisplayedText, next, StringComparison.Ordinal);
            DisplayedText = next;
            _pendingText = null;
            StartFadeInOrIdle(fromOpacity: 0f, nowMs);
            return (true, swapped);
        }

        // Phase.FadingIn
        double tin = ComputeProgress(nowMs);
        if (tin >= 1.0)
        {
            Opacity = 1f;
            _phase = Phase.Idle;
            return (true, false);
        }

        double ease = 1.0 - Math.Pow(1.0 - tin, 3);
        Opacity = _fromOpacity + (1f - _fromOpacity) * (float)ease;
        return (true, false);
    }

    private double ComputeProgress(long nowMs) =>
        _phaseDurationMs <= 0 ? 1.0 : Math.Clamp((nowMs - _phaseStartMs) / _phaseDurationMs, 0.0, 1.0);

    private void StartFadeOut(string pendingText, float fromOpacity, long nowMs)
    {
        _pendingText = pendingText;
        _fromOpacity = Math.Clamp(fromOpacity, 0f, 1f);
        Opacity = _fromOpacity;
        _phaseStartMs = nowMs;
        _phaseDurationMs = Math.Max(1.0, _fadeOutMs * _fromOpacity);
        _phase = Phase.FadingOut;
    }

    private void StartFadeInOrIdle(float fromOpacity, long nowMs)
    {
        if (string.IsNullOrEmpty(DisplayedText))
        {
            _phase = Phase.Idle;
            Opacity = 1f;
            return;
        }

        _fromOpacity = Math.Clamp(fromOpacity, 0f, 1f);
        Opacity = _fromOpacity;
        if (_fromOpacity >= 0.999f)
        {
            _phase = Phase.Idle;
            Opacity = 1f;
            return;
        }

        _phaseStartMs = nowMs;
        _phaseDurationMs = Math.Max(1.0, _fadeInMs * (1f - _fromOpacity));
        _phase = Phase.FadingIn;
    }
}
