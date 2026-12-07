namespace WinIsland.Core;

/// <summary>
/// Pixel arithmetic for app icons. Windows hands icons over as 32-bit bitmaps, and which kind of alpha they carry
/// (premultiplied or not, or none at all) is not written down anywhere, so it is read from the data itself.
/// </summary>
public static class IconPixelMath
{
    /// <summary>
    /// True when no colour channel is larger than its alpha, which is what premultiplied data looks like. Straight-alpha
    /// data breaks that wherever a transparent pixel keeps its colour or a half-transparent one is at full colour.
    /// </summary>
    public static bool LooksPremultiplied(ReadOnlySpan<byte> bgra)
    {
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            byte a = bgra[i + 3];
            if (bgra[i] > a || bgra[i + 1] > a || bgra[i + 2] > a) return false;
        }
        return true;
    }

    /// <summary>True when no pixel has any alpha, so nothing of the image would be visible.</summary>
    public static bool IsBlank(ReadOnlySpan<byte> bgra)
    {
        for (int i = 3; i < bgra.Length; i += 4)
            if (bgra[i] != 0) return false;
        return true;
    }

    /// <summary>A new array holding the pixels with their colour multiplied by their alpha.</summary>
    public static byte[] Premultiply(ReadOnlySpan<byte> bgra)
    {
        var result = new byte[bgra.Length];
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            int a = bgra[i + 3];
            result[i] = (byte)((bgra[i] * a + 127) / 255);
            result[i + 1] = (byte)((bgra[i + 1] * a + 127) / 255);
            result[i + 2] = (byte)((bgra[i + 2] * a + 127) / 255);
            result[i + 3] = (byte)a;
        }
        return result;
    }

    /// <summary>
    /// Premultiplied pixels from whatever came in. A bitmap with colour but no alpha anywhere has no alpha channel (it
    /// is opaque, not invisible); data that already looks premultiplied is kept; anything else is premultiplied.
    /// Always a new array.
    /// </summary>
    public static byte[] ToPremultiplied(ReadOnlySpan<byte> bgra)
    {
        bool anyAlpha = false, anyColour = false;
        for (int i = 0; i + 3 < bgra.Length; i += 4)
        {
            if (bgra[i + 3] != 0) anyAlpha = true;
            if (bgra[i] != 0 || bgra[i + 1] != 0 || bgra[i + 2] != 0) anyColour = true;
        }

        if (!anyAlpha && anyColour)
        {
            var opaque = bgra.ToArray();
            for (int i = 3; i < opaque.Length; i += 4) opaque[i] = 255;
            return opaque;
        }

        return LooksPremultiplied(bgra) ? bgra.ToArray() : Premultiply(bgra);
    }
}
