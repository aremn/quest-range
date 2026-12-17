using StereoKit;

namespace QuestRange;

// Panorama emits a cyan (left) or magenta (right) header, 16 yellow/blue
// bits and a green end marker. Color32 reads the native BGRA byte order here.
readonly record struct Stamp(bool Right, int Value)
{
    public float Focal => (Value >> 8) / 128f;

    internal static Stamp? Decode(ReadOnlySpan<Color32> row)
    {
        int value = 0;
        bool right = false;
        for (int i = 0; i < 18; i++)
        {
            var p = row[(2 * i + 1) * row.Length / 200];
            if (i == 0)
            {
                if (p.r < 200 || !((p.g > 200 && p.b < 55) || (p.b > 200 && p.g < 55))) return null;
                right = p.b > 200;
            }
            else if (i == 17)
            {
                if (p.g < 200 || p.b > 55 || p.r > 55) return null;
            }
            else if (p.g > 200 && p.b > 200 && p.r < 55) value |= 1 << (i - 1);
            else if (p.g > 55 || p.b > 55 || p.r < 200) return null;
        }
        return value >= 256 ? new Stamp(right, value) : null;
    }
}

sealed class Stereo
{
    public const int Rows = 9;
    Stamp? pending;
    long leftTime, acceptedAt;
    Color32[]? left;
    public int Count { get; private set; }
    public int Candidates { get; private set; }
    public float Focal { get; private set; }
    public bool Fresh(long now) => Focal > 0 && now - acceptedAt is >= 0 and <= 200;
    public void Reset()
    {
        pending = null;
        Focal = 0;
    }

    // Keep scanlines from the exact exposure, not a second read of the window.
    public bool Accept(Stamp? tag, Color32[] rows, long time)
    {
        if (tag is not Stamp stamp) return false;
        if (!stamp.Right)
        {
            pending = stamp;
            leftTime = time;
            left = rows;
            return false;
        }
        var expected = pending;
        pending = null;
        if (expected?.Value != stamp.Value || time - leftTime is <= 0 or > 100) return false;
        Candidates++;
        if (!Disparity(left!, rows)) return false;
        acceptedAt = time;
        Focal = stamp.Focal;
        Count++;
        return true;
    }

    // Parallel cameras project scene features farther left in the right eye.
    // Reject HUD, flat images, reverse pairs and ambiguous texture matches.
    internal static bool Disparity(Color32[] a, Color32[] b)
    {
        int width = a.Length / Rows, positive = 0, negative = 0;
        int radius = Math.Clamp(width / 40, 4, 64);
        for (int y = 1; y < Rows; y++)
        for (int x = width / 15; x + 48 < width * 14 / 15; x += Math.Max(48, width / 20))
        {
            int at = y * width + x, best = int.MaxValue, shift = 0, zero = 0, opposite = int.MaxValue;
            for (int d = -radius; d <= radius; d++)
            {
                int error = 0;
                for (int i = at; i < at + 48; i += 2)
                    error += Math.Abs(a[i].g - b[i - d].g);
                if (d == 0) zero = error;
                if (d <= 0) opposite = Math.Min(opposite, error);
                if (error < best) { best = error; shift = d; }
            }
            if (best > 240 || best * 2 + 36 >= zero) continue;
            if (shift > 0 && best * 3 < opposite * 2) positive++;
            if (shift < 0) negative++;
        }
        return positive >= 5 && positive > 3 * negative;
    }
}
