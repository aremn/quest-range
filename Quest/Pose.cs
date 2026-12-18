using StereoKit;

namespace QuestRange;

// Panorama stamps every first-person frame with the camera it was rendered with.
// Sixteen cells, each 1% of the viewport wide: magenta and green headers, 13 digits of
// three bits (red, green, blue) and a checksum digit. Color32 reads the native BGRA order.
readonly record struct FramePose(int Seq, float Yaw, float Pitch, float Focal)
{
    public const int Cells = 16;

    static int Bit(byte channel) => channel > 191 ? 1 : channel < 64 ? 0 : -1;

    static int Digit(Color32 p)
    {
        int r = Bit(p.b), g = Bit(p.g), b = Bit(p.r);
        return r < 0 || g < 0 || b < 0 ? -1 : r * 4 + g * 2 + b;
    }

    // Row through the middle of the stamp. Width is the full viewport width in pixels.
    internal static FramePose? Decode(ReadOnlySpan<Color32> row, int width)
    {
        Span<int> digits = stackalloc int[Cells];
        for (int i = 0; i < Cells; i++)
        {
            int x = (2 * i + 1) * width / 200;
            if (x >= row.Length) return null;
            digits[i] = Digit(row[x]);
            if (digits[i] < 0) return null;
        }
        if (digits[0] != 5 || digits[1] != 2) return null;
        long bits = 0;
        int sum = 0;
        for (int i = 0; i < 13; i++)
        {
            bits |= (long)digits[i + 2] << (3 * i);
            sum += digits[i + 2];
        }
        if ((sum & 7) != digits[15]) return null;
        int focal = (int)(bits >> 29 & 1023);
        if (focal == 0) return null;
        return new FramePose((int)(bits & 255), (bits >> 8 & 4095) * 360f / 4096, (bits >> 20 & 511) / 4f - 40, focal / 1024f);
    }
}
