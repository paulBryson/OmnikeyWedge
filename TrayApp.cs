using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Text;

namespace OmnikeyWedge;

/// <summary>
/// System tray front end: a tray icon with a menu, and a log window that hides to the
/// tray when minimized or closed. Must be created and run on an STA thread.
/// Everything public here is safe to call from the card-reading thread.
/// </summary>
internal sealed class TrayApp : ApplicationContext
{
    private readonly NotifyIcon _icon;
    private readonly LogForm _form;
    private readonly Action _onExit;
    private volatile bool _typingEnabled;
    private bool _exiting;

    public TrayApp(bool typingEnabled, string? csvLogPath, bool showWindow, Action onExit)
    {
        _typingEnabled = typingEnabled;
        _onExit = onExit;
        _form = new LogForm();
        _ = _form.Handle; // create the window handle now so background threads can BeginInvoke on it
        Writer = new FormWriter(_form);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Show log window", null, (_, _) => ShowWindow());
        var typing = new ToolStripMenuItem("Type card IDs") { Checked = typingEnabled, CheckOnClick = true };
        typing.CheckedChanged += (_, _) =>
        {
            _typingEnabled = typing.Checked;
            Writer.WriteLine($"Typing {(typing.Checked ? "enabled" : "disabled")}.");
        };
        menu.Items.Add(typing);
        if (csvLogPath is not null)
        {
            menu.Items.Add("Open card log", null, (_, _) => OpenFile(csvLogPath));
            menu.Items.Add("Open log folder", null, (_, _) => OpenFile(Path.GetDirectoryName(csvLogPath)!));
        }
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("About OmnikeyWedge", null, (_, _) => ShowAbout());
        menu.Items.Add("Exit", null, (_, _) => RequestExit());

        _icon = new NotifyIcon
        {
            Icon = CreateCardIcon(),
            Text = "OmnikeyWedge",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ShowWindow();
        _form.Icon = _icon.Icon;

        if (showWindow) ShowWindow();
        else _icon.ShowBalloonTip(3000, "OmnikeyWedge", "Running in the system tray. Double-click the icon to see the log.", ToolTipIcon.Info);
    }

    /// <summary>Console-style writer that appends to the log window.</summary>
    public TextWriter Writer { get; }

    public bool TypingEnabled => _typingEnabled;

    /// <summary>Sets the tray tooltip (Windows truncates it at 127 characters).</summary>
    public void SetStatus(string text)
    {
        string tip = "OmnikeyWedge - " + text;
        if (tip.Length > 127) tip = tip[..127];
        Post(() => _icon.Text = tip);
    }

    /// <summary>Removes the tray icon and ends the UI thread's message loop.</summary>
    public void Shutdown() => Post(() =>
    {
        _icon.Visible = false;
        _icon.Dispose();
        _form.AllowClose = true;
        _form.Close();
        ExitThread();
    });

    private void RequestExit()
    {
        if (_exiting) return;
        _exiting = true;
        _onExit(); // the card thread stops and then calls Shutdown()
    }

    private void ShowWindow()
    {
        _form.Show();
        _form.WindowState = FormWindowState.Normal;
        _form.Activate();
    }

    private bool _aboutOpen;

    // Shows the product details set in OmnikeyWedge.csproj (Product, Version, Company, ...).
    private void ShowAbout()
    {
        if (_aboutOpen) return;
        _aboutOpen = true;
        try
        {
            var asm = typeof(TrayApp).Assembly;
            string? Attr<T>(Func<T, string> get) where T : Attribute =>
                asm.GetCustomAttributes(typeof(T), false).OfType<T>().Select(get).FirstOrDefault();

            string product = Attr<AssemblyProductAttribute>(a => a.Product) ?? "OmnikeyWedge";
            string version = (Attr<AssemblyInformationalVersionAttribute>(a => a.InformationalVersion) ?? "")
                             .Split('+')[0]; // drop any "+commit" suffix
            string? title = Attr<AssemblyTitleAttribute>(a => a.Title);
            string? company = Attr<AssemblyCompanyAttribute>(a => a.Company);
            string? copyright = Attr<AssemblyCopyrightAttribute>(a => a.Copyright);
            string? authors = asm.GetCustomAttributes<AssemblyMetadataAttribute>()
                                 .FirstOrDefault(m => m.Key == "Authors")?.Value;

            var sb = new StringBuilder();
            sb.AppendLine($"{product} {version}");
            if (!string.IsNullOrEmpty(title) && title != product) sb.AppendLine(title);
            sb.AppendLine();
            if (!string.IsNullOrEmpty(authors)) sb.AppendLine($"Developer: {authors}");
            if (!string.IsNullOrEmpty(company)) sb.AppendLine($"Company: {company}");
            if (!string.IsNullOrEmpty(copyright)) sb.AppendLine(copyright);

            MessageBox.Show(sb.ToString().TrimEnd(), $"About {product}", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        finally { _aboutOpen = false; }
    }

    private void Post(Action a)
    {
        if (_form.IsDisposed) return;
        try { _form.BeginInvoke(a); } catch (InvalidOperationException) { /* form already gone */ }
    }

    private static void OpenFile(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch (Exception ex) { MessageBox.Show($"Could not open {path}:\n{ex.Message}", "OmnikeyWedge"); }
    }

    // Draws a small "badge card" icon so no .ico file has to ship with the exe.
    private static Icon CreateCardIcon()
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var path = new GraphicsPath();
            var r = new Rectangle(2, 6, 28, 20);
            int d = 6;
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            using var fill = new SolidBrush(Color.FromArgb(0, 102, 204));
            g.FillPath(fill, path);
            using var white = new SolidBrush(Color.White);
            g.FillRectangle(white, 6, 11, 7, 9);      // photo
            g.FillRectangle(white, 16, 12, 10, 2);   // text lines
            g.FillRectangle(white, 16, 17, 7, 2);
        }
        return Icon.FromHandle(bmp.GetHicon());
    }

    private sealed class LogForm : Form
    {
        private const int MaxChars = 200_000;
        private readonly TextBox _text;
        public bool AllowClose;

        public LogForm()
        {
            Text = "OmnikeyWedge";
            Size = new Size(720, 420);
            StartPosition = FormStartPosition.CenterScreen;
            _text = new TextBox
            {
                Multiline = true,
                ReadOnly = true,
                ScrollBars = ScrollBars.Both,
                WordWrap = false,
                Dock = DockStyle.Fill,
                Font = new Font("Consolas", 9.5f),
                BackColor = SystemColors.Window,
            };
            Controls.Add(_text);
        }

        public void AppendLine(string line)
        {
            if (_text.TextLength > MaxChars)
                _text.Text = _text.Text[^(MaxChars / 2)..];
            _text.AppendText(line + Environment.NewLine);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (WindowState == FormWindowState.Minimized) Hide(); // minimize to tray
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!AllowClose && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true; // the X button hides to tray; use the tray menu's Exit to quit
                Hide();
                return;
            }
            base.OnFormClosing(e);
        }
    }

    // Buffers characters until a newline, then hands the line to the UI thread.
    private sealed class FormWriter(LogForm form) : TextWriter
    {
        private readonly StringBuilder _line = new();
        public override Encoding Encoding => Encoding.UTF8;

        public override void Write(char value)
        {
            lock (_line)
            {
                if (value == '\r') return;
                if (value != '\n') { _line.Append(value); return; }
                string text = _line.ToString();
                _line.Clear();
                if (form.IsDisposed) return;
                try { form.BeginInvoke(() => form.AppendLine(text)); } catch (InvalidOperationException) { }
            }
        }
    }
}
