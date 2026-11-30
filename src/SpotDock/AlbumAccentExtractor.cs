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
    /// Extracts a vibrant accent color from 32-bpp premultiplied BGRA pixels,
    /// or returns <c>null</c> for monochrome, transparent, or empty images.
    /// </summary>
    public static RgbColor? ExtractVibrantAccent(ReadOnlySpan<byte> pbgraPixels, int width, int height)
    {
        if (width <= 0 || height <= 0) return null;
        long requiredBytes = (long)width * height * 4;
        if (pbgraPixels.Length < requiredBytes) return null;

        Span<float> bucketW = stackalloc float[HueBucketCount];
        Span<float> bucketR = stackalloc float[HueBucketCount];
        Span<float> bucketG = stackalloc float[HueBucketCount];
        Span<float> bucketB = stackalloc float[HueBucketCount];

        int step = Math.Max(1, Math.Min(width, height) / 48);
        int totalSampled = 0;
        int colorfulCount = 0;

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
                if (s < 0.16f || chroma < 0.10f || l < 0.08f || l > 0.92f)
                    continue;

                float lWeight = Math.Clamp(1f - MathF.Abs(l - 0.52f) * 1.15f, 0.2f, 1f);
                float w = (s * s * 0.7f + chroma * 0.3f) * lWeight;

                int bIdx = Math.Clamp((int)(h / 10f), 0, HueBucketCount - 1);
                bucketW[bIdx] += w;
                bucketR[bIdx] += r * w;
                bucketG[bIdx] += g * w;
                bucketB[bIdx] += b * w;
                colorfulCount++;
            }
        }

        if (totalSampled == 0 || colorfulCount == 0)
            return null;
        if ((float)colorfulCount / totalSampled < 0.018f)
            return null;

        int best = -1;
        float bestScore = 0f;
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

        if (best < 0 || bestScore < totalSampled * 0.004f)
            return null;

        int bestPrev = (best + HueBucketCount - 1) % HueBucketCount;
        int bestNext = (best + 1) % HueBucketCount;

        float totalW = bucketW[bestPrev] * 0.5f + bucketW[best] + bucketW[bestNext] * 0.5f;
        if (totalW <= 0f)
            return null;

        float sumR = bucketR[bestPrev] * 0.5f + bucketR[best] + bucketR[bestNext] * 0.5f;
        float sumG = bucketG[bestPrev] * 0.5f + bucketG[best] + bucketG[bestNext] * 0.5f;
        float sumB = bucketB[bestPrev] * 0.5f + bucketB[best] + bucketB[bestNext] * 0.5f;

        byte avgR = (byte)Math.Clamp((int)MathF.Round(sumR / totalW), 0, 255);
        byte avgG = (byte)Math.Clamp((int)MathF.Round(sumG / totalW), 0, 255);
        byte avgB = (byte)Math.Clamp((int)MathF.Round(sumB / totalW), 0, 255);

        RgbToHsl(avgR, avgG, avgB, out _, out float finalS, out _, out _);
        if (finalS < 0.16f)
            return null;

        return new RgbColor(avgR, avgG, avgB);
    }

    /// <summary>
    /// Adjusts an extracted accent for contrast and vibrancy on the progress bar
    /// across dark and light Windows taskbars.
    /// </summary>
    public static RgbColor AdaptForProgress(RgbColor accent, bool lightTheme, bool emphasized)
    {
        RgbToHsl(accent.R, accent.G, accent.B, out float h, out float s, out float l, out _);

        if (!lightTheme)
        {
            float distToBlue = CircularHueDistance(h, 240f);
            float blueLift = distToBlue < 50f ? (1f - distToBlue / 50f) * 0.07f : 0f;

            if (!emphasized)
            {
                s = Math.Clamp(s, 0.50f, 0.85f);
                l = Math.Clamp(l, 0.58f + blueLift, 0.74f);
            }
            else
            {
                s = Math.Clamp(s * 1.12f, 0.65f, 0.95f);
                l = Math.Clamp(l + 0.06f, 0.66f + blueLift * 0.7f, 0.82f);
            }
        }
        else
        {
            float brightHueDrop = 0f;
            if (h is >= 40f and <= 185f)
            {
                float centerDist = MathF.Abs(h - 112.5f) / 72.5f;
                brightHueDrop = Math.Clamp(1f - centerDist * 0.5f, 0.5f, 1f) * 0.06f;
            }

            if (!emphasized)
            {
                s = Math.Clamp(s, 0.52f, 0.88f);
                l = Math.Clamp(l, 0.30f, 0.46f - brightHueDrop);
            }
            else
            {
                s = Math.Clamp(s * 1.12f, 0.68f, 0.95f);
                l = Math.Clamp(l - 0.04f, 0.26f, 0.42f - brightHueDrop);
            }
        }

        return HslToRgb(h, s, l);
    }

    /// <summary>
    /// Adjusts an extracted accent for the soft ambient radial wash behind the artwork.
    /// </summary>
    public static RgbColor AdaptForWash(RgbColor accent, bool lightTheme)
    {
        RgbToHsl(accent.R, accent.G, accent.B, out float h, out float s, out float l, out _);

        if (!lightTheme)
        {
            s = Math.Clamp(s, 0.55f, 0.90f);
            l = Math.Clamp(l, 0.48f, 0.64f);
        }
        else
        {
            s = Math.Clamp(s, 0.50f, 0.85f);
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
