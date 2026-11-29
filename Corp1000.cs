namespace OmnikeyWedge;

/// <summary>
/// Decodes HID Corporate 1000 35-bit prox data, as returned left-aligned by the
/// OMNIKEY 5025-CL GET DATA command (35 data bits followed by zero padding).
///
/// Bit layout (1-indexed, MSB first):
///   1      odd parity over bits 1-35
///   2      even parity over bits 3-34 where i % 3 != 2
///   3-14   company ID (12 bits)
///   15-34  card number (20 bits)
///   35     odd parity over bits 2-33 where i % 3 != 1
/// </summary>
internal static class Corp1000
{
    public static bool TryDecode(byte[] data, out int company, out int card, out string error)
    {
        company = card = 0;
        if (data.Length * 8 < 35)
        {
            error = $"need at least 35 bits, got {data.Length * 8}";
            return false;
        }

        int Bit(int i) => (data[(i - 1) / 8] >> (7 - (i - 1) % 8)) & 1; // 1-indexed

        for (int i = 36; i <= data.Length * 8; i++)
        {
            if (Bit(i) != 0)
            {
                error = "data is longer than 35 bits (not a Corporate 1000 35-bit card)";
                return false;
            }
        }

        int all = 0, even2 = 0, odd35 = 0;
        for (int i = 1; i <= 35; i++) all += Bit(i);
        for (int i = 2; i <= 34; i++) if (i == 2 || (i >= 3 && i % 3 != 2)) even2 += Bit(i);
        for (int i = 2; i <= 35; i++) if (i == 35 || (i <= 33 && i % 3 != 1)) odd35 += Bit(i);

        if (all % 2 != 1 || even2 % 2 != 0 || odd35 % 2 != 1)
        {
            error = "parity check failed (not a Corporate 1000 35-bit card, or a misread)";
            return false;
        }

        for (int i = 3; i <= 14; i++) company = (company << 1) | Bit(i);
        for (int i = 15; i <= 34; i++) card = (card << 1) | Bit(i);
        error = "";
        return true;
    }
}
