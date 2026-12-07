namespace WinIsland.Core;

/// <summary>Picks the best-fitting image out of an .ico file (the raw bytes Windows needs for an HICON).</summary>
public static class IconImagePicker
{
    /// <summary>
    /// Prefers the smallest image that is at least <paramref name="wanted"/> pixels wide, otherwise the
    /// largest one available. The returned bytes are the resource data CreateIconFromResourceEx expects.
    /// </summary>
    public static bool TryPick(byte[] ico, int wanted, out byte[] image, out int size)
    {
        image = Array.Empty<byte>();
        size = 0;
        if (ico.Length < 6 || BitConverter.ToUInt16(ico, 2) != 1) return false;

        int count = BitConverter.ToUInt16(ico, 4);
        int bestSize = 0, bestOffset = 0, bestLength = 0;
        for (int i = 0; i < count; i++)
        {
            int entry = 6 + i * 16;
            if (entry + 16 > ico.Length) break;

            int width = ico[entry] == 0 ? 256 : ico[entry];
            long length = BitConverter.ToUInt32(ico, entry + 8);
            long offset = BitConverter.ToUInt32(ico, entry + 12);
            if (length <= 0 || offset + length > ico.Length) continue;

            bool better = bestSize == 0
                || (bestSize < wanted && width > bestSize)     // current best is too small: any larger one wins
                || (width >= wanted && width < bestSize);      // both are big enough: the smaller wins
            if (better)
            {
                bestSize = width;
                bestOffset = (int)offset;
                bestLength = (int)length;
            }
        }

        if (bestSize == 0) return false;
        image = new byte[bestLength];
        Buffer.BlockCopy(ico, bestOffset, image, 0, bestLength);
        size = bestSize;
        return true;
    }
}
