using System.Numerics;
using OmnikeyWedge;
using static OmnikeyWedge.WinSCard;

// ---------------------------------------------------------------------------
// OmnikeyWedge: reads cards presented to an HID OMNIKEY reader (PC/SC) and types
// the card data into whatever window has focus, like a keyboard wedge.
//
// Usage: OmnikeyWedge [--format corp1000|hex|decimal] [--suffix enter|tab|none]
//                     [--reader <name substring>] [--no-type] [--verbose]
//                     [--log <file.csv> | --no-log] [--show]
//
// Runs in the system tray. Double-click the icon for the log window (--show opens it
// at startup); minimizing or closing the window hides it again. Exit is in the tray menu.
//
// Every card presented is appended to a CSV log (default: card-log.csv next to the exe)
// with columns Timestamp,CardId,Raw,Result.
//
// corp1000 (default): HID Corporate 1000 35-bit, typed as company ID followed by
// the card number zero-padded to 7 digits (e.g. 3460 + 0010803 -> 34600010803).
// ---------------------------------------------------------------------------

string format = "corp1000";
string suffix = "enter";
string readerFilter = "OMNIKEY";
bool typeOutput = true;
bool verbose = false;
string? logPath = Path.Combine(AppContext.BaseDirectory, "card-log.csv");
bool showWindow = false;
const string Usage = "OmnikeyWedge [--format corp1000|hex|decimal] [--suffix enter|tab|none] [--reader <name>]\n" +
                     "             [--no-type] [--verbose] [--log <file.csv> | --no-log] [--show]";

for (int i = 0; i < args.Length; i++)
{
    string a = args[i].ToLowerInvariant();
    string Next() => i + 1 < args.Length ? args[++i] : throw new ArgumentException($"Missing value for {a}");
    switch (a)
    {
        case "--format": format = Next().ToLowerInvariant(); break;
        case "--suffix": suffix = Next().ToLowerInvariant(); break;
        case "--reader": readerFilter = Next(); break;
        case "--no-type": typeOutput = false; break;
        case "--verbose" or "-v": verbose = true; break;
        case "--log": logPath = Path.GetFullPath(Next()); break;
        case "--no-log": logPath = null; break;
        case "--show": showWindow = true; break;
        case "-h" or "--help" or "/?":
            MessageBox.Show(Usage, "OmnikeyWedge");
            return 0;
        default:
            return Fail($"Unknown argument: {args[i]}\n\n{Usage}");
    }
}

if (format is not ("corp1000" or "hex" or "decimal")) return Fail("--format must be corp1000, hex or decimal");
if (suffix is not ("enter" or "tab" or "none")) return Fail("--suffix must be enter, tab or none");

// Only one copy may run, otherwise every card would be typed twice.
using var singleInstance = new Mutex(true, @"Local\OmnikeyWedge", out bool firstInstance);
if (!firstInstance) return Fail("OmnikeyWedge is already running (see the system tray).");

int rc = SCardEstablishContext(SCARD_SCOPE_USER, IntPtr.Zero, IntPtr.Zero, out IntPtr ctx);
if (rc != SCARD_S_SUCCESS) return Fail($"SCardEstablishContext failed: {ErrorText(rc)}");

var cts = new CancellationTokenSource();

// The tray UI runs on its own STA thread; card reading stays on this thread.
TrayApp tray = null!;
using var uiReady = new ManualResetEventSlim();
var uiThread = new Thread(() =>
{
    Application.EnableVisualStyles();
    Application.SetHighDpiMode(HighDpiMode.SystemAware);
    tray = new TrayApp(typeOutput, logPath, showWindow, onExit: () => { cts.Cancel(); SCardCancel(ctx); });
    uiReady.Set();
    Application.Run(tray);
});
uiThread.SetApartmentState(ApartmentState.STA);
uiThread.Start();
uiReady.Wait();
Console.SetOut(tray.Writer);
Console.SetError(tray.Writer);

Console.WriteLine($"OmnikeyWedge - format={format}, suffix={suffix}, typing={(typeOutput ? "on" : "off")}. Use the tray icon's Exit to quit.");
Console.WriteLine(logPath is null ? "Logging: off" : $"Logging to: {logPath}");

try
{
    while (!cts.IsCancellationRequested)
    {
        tray.SetStatus("waiting for reader");
        string? reader = WaitForReader(ctx, readerFilter, cts.Token);
        if (reader is null) break;
        Console.WriteLine($"Using reader: {reader}");
        Console.WriteLine("Present a card...");
        tray.SetStatus("ready");
        WatchReader(ctx, reader, cts.Token);
        if (!cts.IsCancellationRequested) Console.WriteLine("Reader disconnected; waiting for it to return...");
    }
}
finally
{
    SCardReleaseContext(ctx);
    tray.Shutdown();
    uiThread.Join();
}
return 0;

static int Fail(string message)
{
    MessageBox.Show(message, "OmnikeyWedge", MessageBoxButtons.OK, MessageBoxIcon.Error);
    return 1;
}

// Polls until a reader whose name contains the filter is available.
static string? WaitForReader(IntPtr ctx, string filter, CancellationToken ct)
{
    bool reported = false;
    while (!ct.IsCancellationRequested)
    {
        var readers = ListReaders(ctx, out int rc);
        var match = readers.FirstOrDefault(r => r.Contains(filter, StringComparison.OrdinalIgnoreCase));
        if (match is not null) return match;
        if (!reported)
        {
            Console.WriteLine(readers.Count == 0
                ? $"No smart card readers found ({ErrorText(rc)}). Waiting..."
                : $"No reader matching \"{filter}\". Available: {string.Join(", ", readers)}. Waiting...");
            reported = true;
        }
        ct.WaitHandle.WaitOne(2000);
    }
    return null;
}

// Blocks on reader state changes; reads the card each time one is newly presented.
void WatchReader(IntPtr ctx, string reader, CancellationToken ct)
{
    var states = new[] { new SCARD_READERSTATE { szReader = reader, dwCurrentState = SCARD_STATE_UNAWARE, rgbAtr = new byte[36] } };
    bool cardWasPresent = false;
    bool first = true;

    while (!ct.IsCancellationRequested)
    {
        int rc = SCardGetStatusChange(ctx, INFINITE, states, 1);
        if (rc == SCARD_E_CANCELLED) return;
        if (rc != SCARD_S_SUCCESS)
        {
            if (rc is not (SCARD_E_UNKNOWN_READER or SCARD_E_READER_UNAVAILABLE))
                Console.WriteLine($"SCardGetStatusChange: {ErrorText(rc)}");
            return; // reader gone or service problem: go back to waiting for a reader
        }

        uint ev = states[0].dwEventState;
        states[0].dwCurrentState = ev & ~SCARD_STATE_CHANGED;

        bool present = (ev & SCARD_STATE_PRESENT) != 0 && (ev & SCARD_STATE_MUTE) == 0;

        if (verbose)
            Console.WriteLine($"  [state] 0x{ev:X8} {DescribeState(ev)} ATR={Convert.ToHexString(states[0].rgbAtr, 0, (int)Math.Min(states[0].cbAtr, 36u))}");

        // A card already sitting on the reader at startup is ignored until removed and re-presented.
        if (first)
        {
            first = false;
            cardWasPresent = present;
            if (present) Console.WriteLine("  (A card is already on the reader - remove it and present it again.)");
            continue;
        }

        if (present && !cardWasPresent)
        {
            byte[] atr = states[0].rgbAtr.Take((int)states[0].cbAtr).ToArray();
            HandleCard(ctx, reader, atr);
        }
        cardWasPresent = present;
    }
}

static string DescribeState(uint s)
{
    var names = new (uint bit, string name)[]
    {
        (0x0001, "IGNORE"), (0x0002, "CHANGED"), (0x0004, "UNKNOWN"), (0x0008, "UNAVAILABLE"),
        (0x0010, "EMPTY"), (0x0020, "PRESENT"), (0x0040, "ATRMATCH"), (0x0080, "EXCLUSIVE"),
        (0x0100, "INUSE"), (0x0200, "MUTE"), (0x0400, "UNPOWERED"),
    };
    return string.Join("|", names.Where(n => (s & n.bit) != 0).Select(n => n.name));
}

void HandleCard(IntPtr ctx, string reader, byte[] atr)
{
    DateTime when = DateTime.Now;
    Console.WriteLine($"[{when:HH:mm:ss}] Card detected. ATR: {Convert.ToHexString(atr)}");

    byte[]? data = ReadCardId(ctx, reader);
    string source = "GET DATA";
    if (data is null || data.Length == 0)
    {
        data = atr;
        source = "ATR (GET DATA unsupported)";
    }
    if (data.Length == 0)
    {
        Console.WriteLine("  ! No data read from card.");
        LogCard(when, "", "", "no data read");
        return;
    }

    string output;
    if (format == "corp1000")
    {
        if (!Corp1000.TryDecode(data, out int company, out int card, out string err))
        {
            Console.WriteLine($"  ! Raw {Convert.ToHexString(data)}: {err}. Nothing typed.");
            LogCard(when, "", Convert.ToHexString(data), "not typed: " + err);
            return;
        }
        output = $"{company}{card:D7}";
    }
    else
    {
        output = format == "decimal"
            ? new BigInteger(data, isUnsigned: true, isBigEndian: true).ToString()
            : Convert.ToHexString(data);
    }

    Console.WriteLine($"  Raw ({source}): {Convert.ToHexString(data)} -> {output}");
    bool typed = tray.TypingEnabled;
    if (typed) KeyboardTyper.Type(output, suffix);
    LogCard(when, output, Convert.ToHexString(data), typed ? "typed" : "read (typing off)");
    tray.SetStatus($"last card {output} at {when:HH:mm:ss}");
}

// Appends one row to the CSV log. Failures (e.g. the file is open in Excel, which locks it)
// are reported on the console but never stop the wedge.
void LogCard(DateTime when, string cardId, string raw, string result)
{
    if (logPath is null) return;
    static string Csv(string s) => s.IndexOfAny([',', '"', '\n', '\r']) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    try
    {
        bool isNew = !File.Exists(logPath) || new FileInfo(logPath).Length == 0;
        using var w = new StreamWriter(new FileStream(logPath, FileMode.Append, FileAccess.Write, FileShare.Read));
        if (isNew) w.WriteLine("Timestamp,CardId,Raw,Result");
        w.WriteLine(string.Join(",", Csv(when.ToString("yyyy-MM-dd HH:mm:ss")), Csv(cardId), Csv(raw), Csv(result)));
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        Console.WriteLine($"  ! Could not write log ({ex.Message}). Card {cardId} was not logged.");
    }
}

// Sends the PC/SC "GET DATA" pseudo-APDU (FF CA 00 00 00), which OMNIKEY readers
// answer with the card's UID / prox data.
static byte[]? ReadCardId(IntPtr ctx, string reader)
{
    int rc = SCardConnect(ctx, reader, SCARD_SHARE_SHARED, SCARD_PROTOCOL_T0 | SCARD_PROTOCOL_T1, out IntPtr card, out uint proto);
    if (rc != SCARD_S_SUCCESS)
    {
        Console.WriteLine($"  ! SCardConnect: {ErrorText(rc)}");
        return null;
    }
    try
    {
        var pci = new SCARD_IO_REQUEST { dwProtocol = proto, cbPciLength = 8 };
        byte[] apdu = [0xFF, 0xCA, 0x00, 0x00, 0x00];
        byte[] recv = new byte[258];
        uint recvLen = (uint)recv.Length;
        rc = SCardTransmit(card, ref pci, apdu, (uint)apdu.Length, IntPtr.Zero, recv, ref recvLen);
        if (rc != SCARD_S_SUCCESS)
        {
            Console.WriteLine($"  ! SCardTransmit: {ErrorText(rc)}");
            return null;
        }
        if (recvLen < 2) return null;
        byte sw1 = recv[recvLen - 2], sw2 = recv[recvLen - 1];
        if (sw1 != 0x90 || sw2 != 0x00)
        {
            Console.WriteLine($"  ! GET DATA status {sw1:X2}{sw2:X2}");
            return null;
        }
        return recv.Take((int)recvLen - 2).ToArray();
    }
    finally
    {
        SCardDisconnect(card, SCARD_LEAVE_CARD);
    }
}
