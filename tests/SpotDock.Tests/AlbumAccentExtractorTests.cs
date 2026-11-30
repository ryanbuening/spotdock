using SpotDock;
using Xunit;

namespace SpotDock.Tests;

public sealed class AlbumAccentExtractorTests
{
    private static byte[] MakeSolidPbgra(int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        byte[] buf = new byte[w * h * 4];
        byte pr = (byte)(r * a / 255);
        byte pg = (byte)(g * a / 255);
        byte pb = (byte)(b * a / 255);
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = pb;
            buf[i + 1] = pg;
            buf[i + 2] = pr;
            buf[i + 3] = a;
        }
        return buf;
    }

    private static void FillRectPbgra(
        byte[] buf, int imgW, int rx, int ry, int rw, int rh,
        byte r, byte g, byte b, byte a = 255)
    {
        byte pr = (byte)(r * a / 255);
        byte pg = (byte)(g * a / 255);
        byte pb = (byte)(b * a / 255);
        for (int y = ry; y < ry + rh; y++)
        {
            for (int x = rx; x < rx + rw; x++)
            {
                int i = (y * imgW + x) * 4;
                buf[i] = pb;
                buf[i + 1] = pg;
                buf[i + 2] = pr;
                buf[i + 3] = a;
            }
        }
    }

    [Theory]
    [InlineData(225, 45, 55)]   // Vibrant red
    [InlineData(40, 110, 235)]  // Vibrant blue
    [InlineData(30, 215, 96)]   // Spotify green
    [InlineData(170, 60, 220)]  // Purple
    [InlineData(240, 130, 30)]  // Warm orange
    public void ExtractVibrantAccent_SolidVibrantCovers_ReturnsMatchingColor(byte r, byte g, byte b)
    {
        byte[] pixels = MakeSolidPbgra(64, 64, r, g, b);
        RgbColor? accent = AlbumAccentExtractor.ExtractVibrantAccent(pixels, 64, 64);

        Assert.NotNull(accent);
        Assert.InRange(Math.Abs(accent.Value.R - r), 0, 2);
        Assert.InRange(Math.Abs(accent.Value.G - g), 0, 2);
        Assert.InRange(Math.Abs(accent.Value.B - b), 0, 2);
    }

    [Fact]
    public void ExtractVibrantAccent_SmallVibrantDetailOnBlackOrWhite_BeatsNeutralBackground()
    {
        // 10% vivid cyan patch on 90% pure black
        byte[] darkBg = MakeSolidPbgra(100, 100, 0, 0, 0);
        FillRectPbgra(darkBg, 100, 35, 35, 32, 32, 20, 210, 230); // ~10.2%
        RgbColor? fromDark = AlbumAccentExtractor.ExtractVibrantAccent(darkBg, 100, 100);
        Assert.NotNull(fromDark);
        Assert.True(fromDark.Value.G > 180 && fromDark.Value.B > 200);

        // 10% vivid magenta patch on 90% pure white
        byte[] lightBg = MakeSolidPbgra(100, 100, 255, 255, 255);
        FillRectPbgra(lightBg, 100, 35, 35, 32, 32, 225, 40, 165);
        RgbColor? fromLight = AlbumAccentExtractor.ExtractVibrantAccent(lightBg, 100, 100);
        Assert.NotNull(fromLight);
        Assert.True(fromLight.Value.R > 190 && fromLight.Value.B > 130);
    }

    [Fact]
    public void ExtractVibrantAccent_MonochromeAndInvalidBuffers_ReturnNull()
    {
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(ReadOnlySpan<byte>.Empty, 0, 0));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(new byte[10], 10, 10));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(48, 48, 0, 0, 0), 48, 48));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(48, 48, 255, 255, 255), 48, 48));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(48, 48, 128, 128, 128), 48, 48));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(48, 48, 255, 0, 0, a: 0), 48, 48));

        // Monochrome gray gradient
        byte[] grad = new byte[64 * 64 * 4];
        for (int y = 0; y < 64; y++)
        {
            byte v = (byte)(y * 4);
            for (int x = 0; x < 64; x++)
            {
                int i = (y * 64 + x) * 4;
                grad[i] = v;
                grad[i + 1] = v;
                grad[i + 2] = v;
                grad[i + 3] = 255;
            }
        }
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(grad, 64, 64));
    }

    [Fact]
    public void ExtractVibrantAccent_PremultipliedAlpha_UnpremultipliesAccurately()
    {
        byte[] pixels = MakeSolidPbgra(48, 48, 220, 80, 40, a: 180);
        RgbColor? accent = AlbumAccentExtractor.ExtractVibrantAccent(pixels, 48, 48);

        Assert.NotNull(accent);
        Assert.InRange(Math.Abs(accent.Value.R - 220), 0, 4);
        Assert.InRange(Math.Abs(accent.Value.G - 80), 0, 4);
        Assert.InRange(Math.Abs(accent.Value.B - 40), 0, 4);
    }

    [Fact]
    public void AdaptForProgress_ContrastClampsForDarkAndLightThemes()
    {
        var darkBlue = new RgbColor(20, 35, 130);
        RgbColor darkRest = AlbumAccentExtractor.AdaptForProgress(darkBlue, lightTheme: false, emphasized: false);
        RgbColor darkHover = AlbumAccentExtractor.AdaptForProgress(darkBlue, lightTheme: false, emphasized: true);
        Assert.True(RelativeLuminance(darkRest) > RelativeLuminance(darkBlue));
        Assert.True(RelativeLuminance(darkHover) >= RelativeLuminance(darkRest));

        var brightYellow = new RgbColor(250, 245, 140);
        RgbColor lightRest = AlbumAccentExtractor.AdaptForProgress(brightYellow, lightTheme: true, emphasized: false);
        RgbColor lightHover = AlbumAccentExtractor.AdaptForProgress(brightYellow, lightTheme: true, emphasized: true);
        Assert.True(RelativeLuminance(lightRest) < RelativeLuminance(brightYellow));
        Assert.True(RelativeLuminance(lightHover) <= RelativeLuminance(lightRest));
    }

    [Fact]
    public void AdaptForWash_ProducesThemeAppropriateTone()
    {
        var accent = new RgbColor(30, 215, 96);
        RgbColor darkWash = AlbumAccentExtractor.AdaptForWash(accent, lightTheme: false);
        RgbColor lightWash = AlbumAccentExtractor.AdaptForWash(accent, lightTheme: true);

        Assert.True(darkWash.G > darkWash.R && darkWash.G > darkWash.B);
        Assert.True(lightWash.G > lightWash.R && lightWash.G > lightWash.B);

        var deepNavy = new RgbColor(15, 40, 120);
        RgbColor deepDarkWash = AlbumAccentExtractor.AdaptForWash(deepNavy, lightTheme: false);
        RgbColor deepLightWash = AlbumAccentExtractor.AdaptForWash(deepNavy, lightTheme: true);
        Assert.True(RelativeLuminance(deepDarkWash) > RelativeLuminance(deepLightWash));

        var pastelMint = new RgbColor(190, 245, 210);
        RgbColor brightDarkWash = AlbumAccentExtractor.AdaptForWash(pastelMint, lightTheme: false);
        RgbColor brightLightWash = AlbumAccentExtractor.AdaptForWash(pastelMint, lightTheme: true);
        Assert.True(RelativeLuminance(brightDarkWash) > RelativeLuminance(brightLightWash));
    }

    [Fact]
    public void Lerp_InterpolatesAndClamps()
    {
        var a = new RgbColor(0, 100, 200);
        var b = new RgbColor(100, 200, 0);

        Assert.Equal(a, AlbumAccentExtractor.Lerp(a, b, 0f));
        Assert.Equal(a, AlbumAccentExtractor.Lerp(a, b, -0.5f));
        Assert.Equal(new RgbColor(50, 150, 100), AlbumAccentExtractor.Lerp(a, b, 0.5f));
        Assert.Equal(b, AlbumAccentExtractor.Lerp(a, b, 1f));
        Assert.Equal(b, AlbumAccentExtractor.Lerp(a, b, 2f));
    }

    private static float RelativeLuminance(RgbColor c) =>
        (0.2126f * c.R + 0.7152f * c.G + 0.0722f * c.B) / 255f;
}
