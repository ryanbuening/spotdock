namespace SpotDock;

public readonly record struct RgbColor(byte R, byte G, byte B)
{
    public uint ToArgb(byte alpha = 0xFF) =>
        ((uint)alpha << 24) | ((uint)R << 16) | ((uint)G << 8) | B;
}

public static class AlbumAccentExtractor
{
    private const int HueBucketCount = 36;

    /// <summary>
    /// Extracts an adaptive accent color from 32-bpp premultiplied BGRA pixels,
    /// preferring vibrant focal accents and falling back to cohesive muted, dark,
    /// or pastel tones before returning <c>null</c> for monochrome or invalid images.
    /// </summary>
    public static RgbColor? ExtractVibrantAccent(ReadOnlySpan<byte> pbgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        long requiredBytes = (long)width * height * 4;
        if (pbgraPixels.Length < requiredBytes) return null;

        Span<float> vibrantW = stackalloc float[HueBucketCount];
        Span<float> vibrantR = stackalloc float[HueBucketCount];
        Span<float> vibrantG = stackalloc float[HueBucketCount];
        Span<float> vibrantB = stackalloc float[HueBucketCount];

        Span<float> mutedW = stackalloc float[HueBucketCount];
        Span<float> mutedR = stackalloc float[HueBucketCount];
        Span<float> mutedG = stackalloc float[HueBucketCount];
        Span<float> mutedB = stackalloc float[HueBucketCount];
        Span<int> mutedC = stackalloc int[HueBucketCount];

        int step = Math.Max(1, Math.Min(width, height) / 48);
        int totalSampled = 0;
        int vibrantCount = 0;
        int mutedCount = 0;

        for (int y = 0; y < height; y += step)
        {
            int rowOffset = y * width * 4;
            for (int x = 0; x < width; x += step)
            {
                int i = rowOffset + x * 4;
                byte a = pbgraPixels[i + 3];
                if (a < 128) continue;

                totalSampled++;

                byte b = pbgraPixels[i];
                byte g = pbgraPixels[i + 1];
                byte r = pbgraPixels[i + 2];

                if (a < 255)
                {
                    b = (byte)Math.Min(255, b * 255 / a);
                    g = (byte)Math.Min(255, g * 255 / a);
                    r = (byte)Math.Min(255, r * 255 / a);
                }

                RgbToHsl(r, g, b, out float h, out float s, out float l, out float chroma);
                int bIdx = Math.Clamp((int)(h / 10f), 0, HueBucketCount - 1);

                // Tier 1: Vibrant accents (strict enough that muted backgrounds and dark secondary hues do not drown focal details).
                if (s >= 0.32f && chroma >= 0.18f && l >= 0.10f && l <= 0.90f)
                {
                    float lWeight = Math.Clamp(1f - MathF.Abs(l - 0.52f) * 1.15f, 0.25f, 1f);
                    float w = (s * s * 0.7f + chroma * 0.3f) * lWeight;
                    vibrantW[bIdx] += w;
                    vibrantR[bIdx] += r * w;
                    vibrantG[bIdx] += g * w;
                    vibrantB[bIdx] += b * w;
                    vibrantCount++;
                }

                // Tier 2: Muted, moody, earthy, dark, or pastel tones.
                if (s >= 0.10f && chroma >= 0.045f && l >= 0.05f && l <= 0.95f)
                {
                    float lWeight = Math.Clamp(1f - MathF.Abs(l - 0.50f), 0.30f, 1f);
                    float w = (s * 0.65f + chroma * 0.35f) * lWeight;
                    mutedW[bIdx] += w;
                    mutedR[bIdx] += r * w;
                    mutedG[bIdx] += g * w;
                    mutedB[bIdx] += b * w;
                    mutedC[bIdx]++;
                    mutedCount++;
                }
            }
        }

        if (totalSampled == 0)
            return null;

        // Primary pass: vibrant accent.
        if (vibrantCount > 0 && (float)vibrantCount / totalSampled >= 0.018f)
        {
            if (TrySelectBestCluster(
                vibrantW, vibrantR, vibrantG, vibrantB,
                minScore: totalSampled * 0.010f,
                minFinalS: 0.25f,
                minFinalChroma: 0.14f,
                out RgbColor vibrantColor))
            {
                return vibrantColor;
            }
        }

        // Fallback pass: cohesive muted / dark / pastel accent.
        if (mutedCount > 0 && (float)mutedCount / totalSampled >= 0.04f)
        {
            int best = FindBestClusterIndex(mutedW, out float bestScore);
            if (best >= 0 && bestScore >= totalSampled * 0.003f)
            {
                int bestPrev = (best + HueBucketCount - 1) % HueBucketCount;
                int bestNext = (best + 1) % HueBucketCount;
                float clusterCount = mutedC[bestPrev] * 0.5f + mutedC[best] + mutedC[bestNext] * 0.5f;

                // Require both image coverage and hue concentration so random chroma noise in B&W art stays neutral.
                if (clusterCount / totalSampled >= 0.03f && clusterCount / mutedCount >= 0.12f)
                {
                    if (TryAverageCluster(
                        mutedW, mutedR, mutedG, mutedB, best,
                        minFinalS: 0.10f,
                        minFinalChroma: 0.045f,
                        out RgbColor mutedColor))
                    {
                        return mutedColor;
                    }
                }
            }
        }

        return null;
    }

    private static int FindBestClusterIndex(ReadOnlySpan<float> bucketW, out float bestScore)
    {
        int best = -1;
        bestScore = 0f;
        for (int i = 0; i < HueBucketCount; i++)
        {
            int prev = (i + HueBucketCount - 1) % HueBucketCount;
            int next = (i + 1) % HueBucketCount;
            float score = bucketW[prev] * 0.5f + bucketW[i] + bucketW[next] * 0.5f;
            if (score > bestScore)
            {
                bestScore = score;
                best = i;
            }
        }
        return best;
    }

    private static bool TrySelectBestCluster(
        ReadOnlySpan<float> bucketW,
        ReadOnlySpan<float> bucketR,
        ReadOnlySpan<float> bucketG,
        ReadOnlySpan<float> bucketB,
        float minScore,
        float minFinalS,
        float minFinalChroma,
        out RgbColor color)
    {
        int best = FindBestClusterIndex(bucketW, out float bestScore);
        if (best < 0 || bestScore < minScore)
        {
            color = default;
            return false;
        }
        return TryAverageCluster(bucketW, bucketR, bucketG, bucketB, best, minFinalS, minFinalChroma, out color);
    }

    private static bool TryAverageCluster(
        ReadOnlySpan<float> bucketW,
        ReadOnlySpan<float> bucketR,
        ReadOnlySpan<float> bucketG,
        ReadOnlySpan<float> bucketB,
        int best,
        float minFinalS,
        float minFinalChroma,
        out RgbColor color)
    {
        int bestPrev = (best + HueBucketCount - 1) % HueBucketCount;
        int bestNext = (best + 1) % HueBucketCount;

        float totalW = bucketW[bestPrev] * 0.5f + bucketW[best] + bucketW[bestNext] * 0.5f;
        if (totalW <= 0f)
        {
            color = default;
            return false;
        }

        float sumR = bucketR[bestPrev] * 0.5f + bucketR[best] + bucketR[bestNext] * 0.5f;
        float sumG = bucketG[bestPrev] * 0.5f + bucketG[best] + bucketG[bestNext] * 0.5f;
        float sumB = bucketB[bestPrev] * 0.5f + bucketB[best] + bucketB[bestNext] * 0.5f;

        byte avgR = (byte)Math.Clamp((int)MathF.Round(sumR / totalW), 0, 255);
        byte avgG = (byte)Math.Clamp((int)MathF.Round(sumG / totalW), 0, 255);
        byte avgB = (byte)Math.Clamp((int)MathF.Round(sumB / totalW), 0, 255);

        RgbToHsl(avgR, avgG, avgB, out _, out float finalS, out _, out float finalChroma);
        if (finalS < minFinalS || finalChroma < minFinalChroma)
        {
            color = default;
            return false;
        }

        color = new RgbColor(avgR, avgG, avgB);
        return true;
    }

    /// <summary>
    /// Adjusts an extracted accent for contrast and vibrancy on the progress bar
    /// across dark and light Windows taskbars.
    /// </summary>
    public static RgbColor AdaptForProgress(RgbColor accent, bool lightTheme, bool emphasized)
    {
        RgbToHsl(accent.R, accent.G, accent.B, out float h, out float rawS, out float l, out _);
        float s;

        if (!lightTheme)
        {
            float distToBlue = CircularHueDistance(h, 240f);
            float blueLift = distToBlue < 55f ? (1f - distToBlue / 55f) * 0.08f : 0f;

            if (!emphasized)
            {
                float sFloor = SoftSaturationFloor(rawS, 0.34f, 0.50f);
                s = Math.Clamp(rawS, sFloor, 0.85f);
                l = Math.Clamp(l, 0.58f + blueLift, 0.74f);
                return EnsureMinLuminance(h, s, l, minLuminance: 0.20f, maxL: 0.78f);
            }
            else
            {
                float sFloor = SoftSaturationFloor(rawS, 0.46f, 0.65f);
                s = Math.Clamp(rawS * 1.12f, sFloor, 0.95f);
                l = Math.Clamp(l + 0.06f, 0.66f + blueLift * 0.7f, 0.82f);
                return EnsureMinLuminance(h, s, l, minLuminance: 0.28f, maxL: 0.84f);
            }
        }
        else
        {
            float brightHueDrop = 0f;
            if (h is >= 35f and <= 190f)
            {
                float centerDist = MathF.Abs(h - 112.5f) / 77.5f;
                brightHueDrop = Math.Clamp(1f - centerDist * 0.5f, 0.5f, 1f) * 0.07f;
            }

            if (!emphasized)
            {
                float sFloor = SoftSaturationFloor(rawS, 0.34f, 0.52f);
                s = Math.Clamp(rawS, sFloor, 0.88f);
                l = Math.Clamp(l, 0.28f, 0.46f - brightHueDrop);
                return EnsureMaxLuminance(h, s, l, maxLuminance: 0.25f, minL: 0.28f);
            }
            else
            {
                float sFloor = SoftSaturationFloor(rawS, 0.46f, 0.68f);
                s = Math.Clamp(rawS * 1.12f, sFloor, 0.95f);
                l = Math.Clamp(l - 0.04f, 0.24f, 0.42f - brightHueDrop);
                return EnsureMaxLuminance(h, s, l, maxLuminance: 0.20f, minL: 0.24f);
            }
        }
    }

    /// <summary>
    /// Adjusts an extracted accent for the soft ambient radial wash behind the artwork.
    /// </summary>
    public static RgbColor AdaptForWash(RgbColor accent, bool lightTheme)
    {
        RgbToHsl(accent.R, accent.G, accent.B, out float h, out float rawS, out float l, out _);
        float s;

        if (!lightTheme)
        {
            float distToBlue = CircularHueDistance(h, 240f);
            float blueLift = distToBlue < 55f ? (1f - distToBlue / 55f) * 0.08f : 0f;
            float sFloor = SoftSaturationFloor(rawS, 0.38f, 0.55f);
            s = Math.Clamp(rawS, sFloor, 0.90f);
            l = Math.Clamp(l, 0.48f + blueLift, 0.66f);
        }
        else
        {
            float sFloor = SoftSaturationFloor(rawS, 0.34f, 0.50f);
            s = Math.Clamp(rawS, sFloor, 0.85f);
            l = Math.Clamp(l, 0.36f, 0.52f);
        }

        return HslToRgb(h, s, l);
    }

    /// <summary>
    /// Linearly interpolates between two RGB colors.
    /// </summary>
    public static RgbColor Lerp(RgbColor a, RgbColor b, float t)
    {
        t = Math.Clamp(t, 0f, 1f);
        byte r = (byte)Math.Clamp((int)MathF.Round(a.R + (b.R - a.R) * t), 0, 255);
        byte g = (byte)Math.Clamp((int)MathF.Round(a.G + (b.G - a.G) * t), 0, 255);
        byte bl = (byte)Math.Clamp((int)MathF.Round(a.B + (b.B - a.B) * t), 0, 255);
        return new RgbColor(r, g, bl);
    }

    private static float SoftSaturationFloor(float rawS, float mutedFloor, float vibrantFloor)
    {
        float t = Math.Clamp((rawS - 0.10f) / 0.30f, 0f, 1f);
        return mutedFloor + (vibrantFloor - mutedFloor) * t;
    }

    private static RgbColor EnsureMinLuminance(float h, float s, float l, float minLuminance, float maxL)
    {
        RgbColor rgb = HslToRgb(h, s, l);
        for (int step = 0; step < 8 && WcagRelativeLuminance(rgb) < minLuminance && l < maxL; step++)
        {
            l = MathF.Min(maxL, l + 0.025f);
            rgb = HslToRgb(h, s, l);
        }
        return rgb;
    }

    private static RgbColor EnsureMaxLuminance(float h, float s, float l, float maxLuminance, float minL)
    {
        RgbColor rgb = HslToRgb(h, s, l);
        for (int step = 0; step < 8 && WcagRelativeLuminance(rgb) > maxLuminance && l > minL; step++)
        {
            l = MathF.Max(minL, l - 0.025f);
            rgb = HslToRgb(h, s, l);
        }
        return rgb;
    }

    private static float WcagRelativeLuminance(RgbColor c)
    {
        static float Linearize(byte channel)
        {
            float v = channel / 255f;
            return v <= 0.03928f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
        }

        return 0.2126f * Linearize(c.R) + 0.7152f * Linearize(c.G) + 0.0722f * Linearize(c.B);
    }

    private static float CircularHueDistance(float a, float b)
    {
        float diff = MathF.Abs(a - b) % 360f;
        return diff > 180f ? 360f - diff : diff;
    }

    private static void RgbToHsl(
        byte rByte, byte gByte, byte bByte,
        out float h, out float s, out float l, out float chroma)
    {
        float r = rByte / 255f;
        float g = gByte / 255f;
        float b = bByte / 255f;

        float max = MathF.Max(r, MathF.Max(g, b));
        float min = MathF.Min(r, MathF.Min(g, b));
        chroma = max - min;
        l = (max + min) * 0.5f;

        if (chroma <= 1e-5f)
        {
            h = 0f;
            s = 0f;
            return;
        }

        s = chroma / (1f - MathF.Abs(2f * l - 1f));
        s = Math.Clamp(s, 0f, 1f);

        if (max == r)
            h = ((g - b) / chroma) % 6f;
        else if (max == g)
            h = (b - r) / chroma + 2f;
        else
            h = (r - g) / chroma + 4f;

        h *= 60f;
        if (h < 0f) h += 360f;
    }

    private static RgbColor HslToRgb(float h, float s, float l)
    {
        h = ((h % 360f) + 360f) % 360f;
        s = Math.Clamp(s, 0f, 1f);
        l = Math.Clamp(l, 0f, 1f);

        float c = (1f - MathF.Abs(2f * l - 1f)) * s;
        float x = c * (1f - MathF.Abs((h / 60f) % 2f - 1f));
        float m = l - c * 0.5f;

        float r1, g1, b1;
        if (h < 60f) { r1 = c; g1 = x; b1 = 0f; }
        else if (h < 120f) { r1 = x; g1 = c; b1 = 0f; }
        else if (h < 180f) { r1 = 0f; g1 = c; b1 = x; }
        else if (h < 240f) { r1 = 0f; g1 = x; b1 = c; }
        else if (h < 300f) { r1 = x; g1 = 0f; b1 = c; }
        else { r1 = c; g1 = 0f; b1 = x; }

        byte r = (byte)Math.Clamp((int)MathF.Round((r1 + m) * 255f), 0, 255);
        byte g = (byte)Math.Clamp((int)MathF.Round((g1 + m) * 255f), 0, 255);
        byte b = (byte)Math.Clamp((int)MathF.Round((b1 + m) * 255f), 0, 255);
        return new RgbColor(r, g, b);
    }
}
