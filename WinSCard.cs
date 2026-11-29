using System.Runtime.InteropServices;

namespace OmnikeyWedge;

/// <summary>P/Invoke surface for the Windows PC/SC smart card API (winscard.dll).</summary>
internal static class WinSCard
{
    public const uint SCARD_SCOPE_USER = 0;
    public const uint SCARD_SHARE_SHARED = 2;
    public const uint SCARD_PROTOCOL_T0 = 1;
    public const uint SCARD_PROTOCOL_T1 = 2;
    public const uint SCARD_LEAVE_CARD = 0;
    public const uint INFINITE = 0xFFFFFFFF;

    // Reader states
    public const uint SCARD_STATE_UNAWARE = 0x0000;
    public const uint SCARD_STATE_CHANGED = 0x0002;
    public const uint SCARD_STATE_EMPTY = 0x0010;
    public const uint SCARD_STATE_PRESENT = 0x0020;
    public const uint SCARD_STATE_MUTE = 0x0200;

    // Return codes
    public const int SCARD_S_SUCCESS = 0;
    public const int SCARD_E_CANCELLED = unchecked((int)0x80100002);
    public const int SCARD_E_TIMEOUT = unchecked((int)0x8010000A);
    public const int SCARD_E_NO_SERVICE = unchecked((int)0x8010001D);
    public const int SCARD_E_SERVICE_STOPPED = unchecked((int)0x8010001E);
    public const int SCARD_E_NO_READERS_AVAILABLE = unchecked((int)0x8010002E);
    public const int SCARD_E_UNKNOWN_READER = unchecked((int)0x80100009);
    public const int SCARD_E_READER_UNAVAILABLE = unchecked((int)0x80100017);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct SCARD_READERSTATE
    {
        [MarshalAs(UnmanagedType.LPWStr)] public string szReader;
        public IntPtr pvUserData;
        public uint dwCurrentState;
        public uint dwEventState;
        public uint cbAtr;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 36)] public byte[] rgbAtr;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct SCARD_IO_REQUEST
    {
        public uint dwProtocol;
        public uint cbPciLength;
    }

    [DllImport("winscard.dll")]
    public static extern int SCardEstablishContext(uint dwScope, IntPtr pvReserved1, IntPtr pvReserved2, out IntPtr phContext);

    [DllImport("winscard.dll")]
    public static extern int SCardReleaseContext(IntPtr hContext);

    [DllImport("winscard.dll")]
    public static extern int SCardCancel(IntPtr hContext);

    [DllImport("winscard.dll", EntryPoint = "SCardListReadersW", CharSet = CharSet.Unicode)]
    public static extern int SCardListReaders(IntPtr hContext, string? mszGroups, char[]? mszReaders, ref uint pcchReaders);

    [DllImport("winscard.dll", EntryPoint = "SCardGetStatusChangeW", CharSet = CharSet.Unicode)]
    public static extern int SCardGetStatusChange(IntPtr hContext, uint dwTimeout, [In, Out] SCARD_READERSTATE[] rgReaderStates, uint cReaders);

    [DllImport("winscard.dll", EntryPoint = "SCardConnectW", CharSet = CharSet.Unicode)]
    public static extern int SCardConnect(IntPtr hContext, string szReader, uint dwShareMode, uint dwPreferredProtocols, out IntPtr phCard, out uint pdwActiveProtocol);

    [DllImport("winscard.dll")]
    public static extern int SCardDisconnect(IntPtr hCard, uint dwDisposition);

    [DllImport("winscard.dll")]
    public static extern int SCardTransmit(IntPtr hCard, ref SCARD_IO_REQUEST pioSendPci, byte[] pbSendBuffer, uint cbSendLength,
        IntPtr pioRecvPci, byte[] pbRecvBuffer, ref uint pcbRecvLength);

    public static string ErrorText(int code) => code switch
    {
        SCARD_E_NO_READERS_AVAILABLE => "No readers available",
        SCARD_E_NO_SERVICE => "Smart card service not running",
        SCARD_E_SERVICE_STOPPED => "Smart card service stopped",
        SCARD_E_UNKNOWN_READER => "Unknown reader",
        SCARD_E_READER_UNAVAILABLE => "Reader unavailable",
        SCARD_E_TIMEOUT => "Timeout",
        SCARD_E_CANCELLED => "Cancelled",
        _ => $"0x{code:X8}"
    };

    /// <summary>Returns all reader names currently known to PC/SC.</summary>
    public static List<string> ListReaders(IntPtr ctx, out int rc)
    {
        uint len = 0;
        rc = SCardListReaders(ctx, null, null, ref len);
        if (rc != SCARD_S_SUCCESS) return [];
        var buf = new char[len];
        rc = SCardListReaders(ctx, null, buf, ref len);
        if (rc != SCARD_S_SUCCESS) return [];
        return new string(buf, 0, (int)len)
            .Split('\0', StringSplitOptions.RemoveEmptyEntries)
            .ToList();
    }
}
