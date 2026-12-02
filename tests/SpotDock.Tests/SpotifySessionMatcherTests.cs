using SpotDock;
using Xunit;

namespace SpotDock.Tests;

public sealed class SpotifySessionMatcherTests
{
    [Theory]
    [InlineData("Spotify.exe", true, true, false)]
    [InlineData("SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify", true, true, false)]
    [InlineData("msedge_open.spotify.com-1234", true, false, true)]
    [InlineData("open.spotify.com-3902E5C4_1234!App", true, false, true)]
    [InlineData("Chrome._crx_pjibgclleladliembfgfagdaldikeohf", true, false, true)]
    [InlineData("Brave._crx_pjibgclleladliembfgfagdaldikeohf", true, false, true)]
    [InlineData("chrome.exe", false, false, false)]
    [InlineData("msedge.exe", false, false, false)]
    [InlineData("vlc.exe", false, false, false)]
    [InlineData("", false, false, false)]
    [InlineData(null, false, false, false)]
    public void AppIdClassification_MatchesDesktopPwaAndNonSpotify(
        string? appId, bool isSpotify, bool isDesktop, bool isPwa)
    {
        Assert.Equal(isSpotify, SpotifySessionMatcher.IsSpotifyAppId(appId));
        Assert.Equal(isDesktop, SpotifySessionMatcher.IsSpotifyDesktopAppId(appId));
        Assert.Equal(isPwa, SpotifySessionMatcher.IsSpotifyPwaAppId(appId));
    }
}
