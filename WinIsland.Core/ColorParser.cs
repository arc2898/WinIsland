using System.Globalization;

namespace WinIsland.Core;

public static class ColorParser
{
    /// <summary>Accepts #RRGGBB or #AARRGGBB (the leading # is optional).</summary>
    public static bool TryParseHex(string? text, out byte a, out byte r, out byte g, out byte b)
    {
        a = 255; r = g = b = 0;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = text.Trim().TrimStart('#');
        if (s.Length != 6 && s.Length != 8) return false;
        if (!uint.TryParse(s, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out uint v)) return false;

        if (s.Length == 8) a = (byte)(v >> 24);
        r = (byte)(v >> 16);
        g = (byte)(v >> 8);
        b = (byte)v;
        return true;
    }
}
