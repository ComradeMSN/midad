namespace Midad.Engine;

/// <summary>
/// Colours protected by Border-Lock: pure black and pure red borders, plus colours the user adds
/// (for example the sea, per the user). A pixel counts as locked when it is (nearly) opaque and within
/// a small distance of a lock colour, so slightly off-black border pixels still hold the fill back.
/// </summary>
public static class BorderLock
{
    public const uint Black = 0xFF000000u, Red = 0xFFFF0000u;
    private const int BuiltInSlack = 24, CustomSlack = 6;

    private static uint[] _custom = [];

    /// <summary>The colours the user added (straight 0xAARRGGBB).</summary>
    public static IReadOnlyList<uint> Custom => _custom;

    public static void SetCustom(IEnumerable<uint> colors) => Volatile.Write(ref _custom, colors.Distinct().ToArray());

    /// <summary>Straight 0xAARRGGBB.</summary>
    public static bool IsLocked(uint c)
    {
        if ((c >> 24) < 200) return false;
        if (Close(c, Black, BuiltInSlack) || Close(c, Red, BuiltInSlack)) return true;
        foreach (var k in Volatile.Read(ref _custom))
            if (Close(c, k, CustomSlack)) return true;
        return false;
    }

    public static bool IsLocked(byte r, byte g, byte b, byte a) => IsLocked(((uint)a << 24) | ((uint)r << 16) | ((uint)g << 8) | b);

    private static bool Close(uint a, uint b, int slack) =>
        Math.Abs((int)((a >> 16) & 0xFF) - (int)((b >> 16) & 0xFF)) <= slack
        && Math.Abs((int)((a >> 8) & 0xFF) - (int)((b >> 8) & 0xFF)) <= slack
        && Math.Abs((int)(a & 0xFF) - (int)(b & 0xFF)) <= slack;
}
