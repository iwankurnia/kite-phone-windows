// Stand-in for KitePhone.Agent.QrCode (the agent builder writes the real encoder at the same time), so the
// Phone window builds and its demo draws something code-shaped: three finder patterns and a fixed
// pseudo-random body. It is NOT a readable QR code. Not part of the app.
namespace KitePhone.Agent;

public static class QrCode
{
    public static bool[,] Encode(string text)
    {
        const int n = 29;                          // version 3
        var m = new bool[n, n];
        uint seed = 2166136261;
        foreach (char c in text) seed = (seed ^ c) * 16777619;
        for (int y = 0; y < n; y++)
            for (int x = 0; x < n; x++)
            {
                seed = seed * 1103515245 + 12345;
                m[y, x] = (seed >> 16 & 1) == 1;
            }
        void Finder(int ox, int oy)
        {
            for (int y = -1; y <= 7; y++)
                for (int x = -1; x <= 7; x++)
                {
                    int px = ox + x, py = oy + y;
                    if (px < 0 || py < 0 || px >= n || py >= n) continue;
                    bool ring = x is 0 or 6 || y is 0 or 6, core = x is >= 2 and <= 4 && y is >= 2 and <= 4;
                    m[py, px] = x is >= 0 and <= 6 && y is >= 0 and <= 6 && (ring || core);
                }
        }
        Finder(0, 0);
        Finder(n - 7, 0);
        Finder(0, n - 7);
        return m;
    }
}
