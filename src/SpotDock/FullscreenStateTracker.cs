namespace SpotDock;

/// <summary>
/// Tracks monitor fullscreen state with a steady-state poll cache, a short
/// confirmation window when entering fullscreen (so transient startup/maximize
/// frames from custom-chrome apps like Visual Studio do not blink the widget
/// off and back on), immediate exit when fullscreen ends, and an invalidation
/// sequence so foreground/display events arriving during an in-flight probe
/// trigger an immediate re-check instead of being dropped.
/// </summary>
public sealed class FullscreenStateTracker
{
    public static readonly TimeSpan DefaultIdlePollInterval = TimeSpan.FromSeconds(1);
    public static readonly TimeSpan DefaultPendingPollInterval = TimeSpan.FromMilliseconds(180);
    public static readonly TimeSpan DefaultEnterConfirmDuration = TimeSpan.FromMilliseconds(400);

    private readonly TimeSpan _idlePollInterval;
    private readonly TimeSpan _pendingPollInterval;
    private readonly TimeSpan _enterConfirmDuration;

    private bool _isFullscreen;
    private bool _queryRunning;
    private DateTime _lastCompletedAt = DateTime.MinValue;
    private DateTime? _pendingEnterSince;
    private int _invalidationSeq;
    private int _lastCompletedSeq = -1;

    public FullscreenStateTracker(
        TimeSpan? idlePollInterval = null,
        TimeSpan? pendingPollInterval = null,
        TimeSpan? enterConfirmDuration = null)
    {
        _idlePollInterval = idlePollInterval ?? DefaultIdlePollInterval;
        _pendingPollInterval = pendingPollInterval ?? DefaultPendingPollInterval;
        _enterConfirmDuration = enterConfirmDuration ?? DefaultEnterConfirmDuration;
    }

    public bool IsFullscreen => _isFullscreen;
    public bool IsPendingEnter => _pendingEnterSince.HasValue;

    public void Invalidate()
    {
        _invalidationSeq++;
    }

    public bool TryBeginQuery(DateTime nowUtc, out int querySeq)
    {
        if (_queryRunning)
        {
            querySeq = 0;
            return false;
        }

        bool invalidated = _invalidationSeq != _lastCompletedSeq;
        TimeSpan interval = _pendingEnterSince.HasValue ? _pendingPollInterval : _idlePollInterval;
        if (!invalidated && nowUtc - _lastCompletedAt < interval)
        {
            querySeq = 0;
            return false;
        }

        _queryRunning = true;
        querySeq = _invalidationSeq;
        return true;
    }

    public (bool StateChanged, bool NeedsRecheck) CompleteQuery(bool detected, DateTime nowUtc, int querySeq)
    {
        DateTime prevCompletedAt = _lastCompletedAt;
        _queryRunning = false;
        _lastCompletedAt = nowUtc;
        _lastCompletedSeq = querySeq;

        bool needsRecheck = _invalidationSeq != querySeq;
        bool prev = _isFullscreen;

        if (!detected)
        {
            _pendingEnterSince = null;
            _isFullscreen = false;
        }
        else if (!_isFullscreen)
        {
            bool stalePending = _pendingEnterSince.HasValue
                && (prevCompletedAt == DateTime.MinValue || nowUtc - prevCompletedAt > _idlePollInterval);
            if (_pendingEnterSince is null || stalePending)
            {
                _pendingEnterSince = nowUtc;
            }
            else if (!needsRecheck && nowUtc - _pendingEnterSince.Value >= _enterConfirmDuration)
            {
                _isFullscreen = true;
                _pendingEnterSince = null;
            }
        }

        return (prev != _isFullscreen, needsRecheck);
    }
}
