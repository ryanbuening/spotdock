namespace SpotDock;

public sealed record TrackInfo(string Title, string Artist, bool IsPlaying,
    TimeSpan Position, TimeSpan Duration, DateTime PositionAtUtc);

/// <summary>
/// Pure, platform-independent Spotify SMTC app-ID classification helpers.
/// </summary>
internal static class SpotifySessionMatcher
{
    internal const string ChromiumSpotifyPwaId = "pjibgclleladliembfgfagdaldikeohf";

    public static bool IsSpotifyPwaAppId(string? appId) =>
        !string.IsNullOrWhiteSpace(appId) &&
        (appId.Contains("open.spotify.com", StringComparison.OrdinalIgnoreCase) ||
         appId.Contains(ChromiumSpotifyPwaId, StringComparison.OrdinalIgnoreCase));

    public static bool IsSpotifyDesktopAppId(string? appId) =>
        !string.IsNullOrWhiteSpace(appId) &&
        appId.Contains("spotify", StringComparison.OrdinalIgnoreCase) &&
        !IsSpotifyPwaAppId(appId);

    public static bool IsSpotifyAppId(string? appId) =>
        IsSpotifyDesktopAppId(appId) || IsSpotifyPwaAppId(appId);
}
