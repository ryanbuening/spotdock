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

    [Theory]
    [InlineData(0x56, 0x4E, 0x64)] // Dusty violet (moody atmospheric cover)
    [InlineData(0x56, 0x63, 0x75)] // Dusty slate blue
    [InlineData(0x4F, 0x59, 0x40)] // Muted olive
    [InlineData(0xCA, 0xDB, 0xC8)] // Soft sage
    [InlineData(0x0C, 0x14, 0x26)] // Very dark midnight navy
    [InlineData(0xF5, 0xDA, 0xE4)] // Soft pastel blush
    public void ExtractVibrantAccent_MutedDarkAndPastelCovers_ReturnsCohesiveAccent(byte r, byte g, byte b)
    {
        byte[] pixels = MakeSolidPbgra(64, 64, r, g, b);
        RgbColor? accent = AlbumAccentExtractor.ExtractVibrantAccent(pixels, 64, 64);

        Assert.NotNull(accent);
        Assert.InRange(Math.Abs(accent.Value.R - r), 0, 2);
        Assert.InRange(Math.Abs(accent.Value.G - g), 0, 2);
        Assert.InRange(Math.Abs(accent.Value.B - b), 0, 2);
    }

    [Fact]
    public void ExtractVibrantAccent_SplitToneMutedCover_PicksDominantMutedHue()
    {
        // Models a moody forest cover: 45% dusty violet, 20% dark rust bark, 35% dark neutral shadows
        byte[] pixels = MakeSolidPbgra(64, 64, 24, 24, 24);
        FillRectPbgra(pixels, 64, 0, 0, 64, 29, 0x57, 0x4E, 0x65);   // ~45% dusty violet
        FillRectPbgra(pixels, 64, 0, 29, 64, 13, 0x5A, 0x3A, 0x30);  // ~20% dark rust bark

        RgbColor? accent = AlbumAccentExtractor.ExtractVibrantAccent(pixels, 64, 64);
        Assert.NotNull(accent);
        Assert.True(accent.Value.B > accent.Value.R && accent.Value.B > accent.Value.G);
    }

    [Fact]
    public void ExtractVibrantAccent_FramedCoverWithSmallMutedInset_ExtractsInsetColor()
    {
        // Models a minimalist framed cover: ~81% off-white border, small dark indigo inset (~10% dark tones)
        byte[] pixels = MakeSolidPbgra(100, 100, 0xEE, 0xF0, 0xEF);
        FillRectPbgra(pixels, 100, 34, 34, 32, 32, 0x47, 0x45, 0x6A);

        RgbColor? accent = AlbumAccentExtractor.ExtractVibrantAccent(pixels, 100, 100);
        Assert.NotNull(accent);
        Assert.InRange(Math.Abs(accent.Value.R - 0x47), 0, 2);
        Assert.InRange(Math.Abs(accent.Value.G - 0x45), 0, 2);
        Assert.InRange(Math.Abs(accent.Value.B - 0x6A), 0, 2);
    }

    [Fact]
    public void ExtractVibrantAccent_SmallVibrantAccent_BeatsLargeMutedBackground()
    {
        // 90% muted dusty slate background with a 10% vivid orange focal detail
        byte[] pixels = MakeSolidPbgra(100, 100, 0x56, 0x63, 0x75);
        FillRectPbgra(pixels, 100, 34, 34, 32, 32, 240, 106, 24);

        RgbColor? accent = AlbumAccentExtractor.ExtractVibrantAccent(pixels, 100, 100);
        Assert.NotNull(accent);
        Assert.True(accent.Value.R > 210 && accent.Value.G > 80 && accent.Value.B < 60);
    }

    [Fact]
    public void ExtractVibrantAccent_NearNeutralTintsNoisyBwAndTinyBadges_ReturnNull()
    {
        // Near-neutral warm/cool paper tints should stay neutral
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(64, 64, 0xF2, 0xEF, 0xE9), 64, 64));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(64, 64, 0xDC, 0xE0, 0xE4), 64, 64));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(64, 64, 0x2B, 0x29, 0x27), 64, 64));
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(MakeSolidPbgra(64, 64, 0x8F, 0x88, 0x82), 64, 64));

        // 1% red corner badge on 99% neutral gray should not tint the whole widget
        byte[] badge = MakeSolidPbgra(100, 100, 128, 128, 128);
        FillRectPbgra(badge, 100, 0, 0, 10, 10, 230, 30, 30);
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(badge, 100, 100));

        // B&W photo with deterministic pseudo-random JPEG chroma noise (+/-12)
        byte[] noisyBw = new byte[64 * 64 * 4];
        var rng = new Random(12345);
        for (int i = 0; i < noisyBw.Length; i += 4)
        {
            int v = rng.Next(20, 236);
            noisyBw[i] = (byte)Math.Clamp(v + rng.Next(-12, 13), 0, 255);
            noisyBw[i + 1] = (byte)Math.Clamp(v + rng.Next(-12, 13), 0, 255);
            noisyBw[i + 2] = (byte)Math.Clamp(v + rng.Next(-12, 13), 0, 255);
            noisyBw[i + 3] = 255;
        }
        Assert.Null(AlbumAccentExtractor.ExtractVibrantAccent(noisyBw, 64, 64));
    }

    [Fact]
    public void AdaptForProgress_ContrastClampsForDarkAndLightThemes()
    {
        var darkBlue = new RgbColor(20, 35, 130);
        RgbColor darkRest = AlbumAccentExtractor.AdaptForProgress(darkBlue, lightTheme: false, emphasized: false);
        RgbColor darkHover = AlbumAccentExtractor.AdaptForProgress(darkBlue, lightTheme: false, emphasized: true);
        Assert.True(RelativeLuminance(darkRest) > RelativeLuminance(darkBlue));
        Assert.True(RelativeLuminance(darkHover) >= RelativeLuminance(darkRest));
        Assert.True(ContrastRatio(darkRest, new RgbColor(28, 28, 28)) >= 4.0f);

        var brightYellow = new RgbColor(250, 245, 140);
        RgbColor lightRest = AlbumAccentExtractor.AdaptForProgress(brightYellow, lightTheme: true, emphasized: false);
        RgbColor lightHover = AlbumAccentExtractor.AdaptForProgress(brightYellow, lightTheme: true, emphasized: true);
        Assert.True(RelativeLuminance(lightRest) < RelativeLuminance(brightYellow));
        Assert.True(RelativeLuminance(lightHover) <= RelativeLuminance(lightRest));
        Assert.True(ContrastRatio(lightRest, new RgbColor(243, 243, 243)) >= 3.0f);

        var brightCyan = new RgbColor(30, 235, 235);
        RgbColor cyanLightRest = AlbumAccentExtractor.AdaptForProgress(brightCyan, lightTheme: true, emphasized: false);
        Assert.True(ContrastRatio(cyanLightRest, new RgbColor(243, 243, 243)) >= 3.0f);
    }

    [Fact]
    public void AdaptForProgressAndWash_MutedAccentStaysCalmerThanVibrantAccent()
    {
        var mutedViolet = new RgbColor(0x56, 0x4E, 0x64);
        var vibrantViolet = new RgbColor(0x6D, 0x28, 0xD9);

        RgbColor mutedRest = AlbumAccentExtractor.AdaptForProgress(mutedViolet, lightTheme: false, emphasized: false);
        RgbColor vibrantRest = AlbumAccentExtractor.AdaptForProgress(vibrantViolet, lightTheme: false, emphasized: false);
        Assert.True(ColorChroma(mutedRest) < ColorChroma(vibrantRest));
        Assert.True(ColorChroma(mutedRest) >= 0.12f);

        RgbColor mutedWash = AlbumAccentExtractor.AdaptForWash(mutedViolet, lightTheme: false);
        RgbColor vibrantWash = AlbumAccentExtractor.AdaptForWash(vibrantViolet, lightTheme: false);
        Assert.True(ColorChroma(mutedWash) < ColorChroma(vibrantWash));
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

    private static float WcagLuminance(RgbColor c)
    {
        static float Lin(byte v)
        {
            float f = v / 255f;
            return f <= 0.03928f ? f / 12.92f : MathF.Pow((f + 0.055f) / 1.055f, 2.4f);
        }
        return 0.2126f * Lin(c.R) + 0.7152f * Lin(c.G) + 0.0722f * Lin(c.B);
    }

    private static float ContrastRatio(RgbColor a, RgbColor b)
    {
        float la = WcagLuminance(a);
        float lb = WcagLuminance(b);
        if (la < lb) (la, lb) = (lb, la);
        return (la + 0.05f) / (lb + 0.05f);
    }

    private static float ColorChroma(RgbColor c) =>
        (Math.Max(c.R, Math.Max(c.G, c.B)) - Math.Min(c.R, Math.Min(c.G, c.B))) / 255f;
}
