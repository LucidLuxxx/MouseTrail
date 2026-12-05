using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Windows.Forms;

public class MouseTrail : Form
{
    [StructLayout(LayoutKind.Sequential)]
    struct RAWINPUTDEVICE { public ushort UsagePage; public ushort Usage; public uint Flags; public IntPtr Target; }

    [DllImport("user32.dll", SetLastError = true)]
    static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] devices, uint count, uint size);
    [DllImport("user32.dll")]
    static extern uint GetRawInputData(IntPtr input, uint command, IntPtr data, ref uint size, uint headerSize);
    [DllImport("user32.dll")]
    static extern bool SetProcessDPIAware();

    struct Dot { public float X; public float Y; public long Time; public bool Click; }

    readonly Queue<Dot> dots = new Queue<Dot>();
    readonly Queue<long> reports = new Queue<long>();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Timer timer = new Timer();
    readonly IntPtr buffer = Marshal.AllocHGlobal(256);
    readonly Font font = new Font("Consolas", 14);

    float x, y, scale = 1f;
    int trailMs = 1000, dotSize = 4, peak = 0;
    long lastDraw = 0, frozenAt = 0;
    bool frozen = false;

    MouseTrail()
    {
        Screen screen = Screen.FromPoint(Cursor.Position);
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        Bounds = screen.Bounds;
        BackColor = Color.Black;
        DoubleBuffered = true;
        KeyPreview = true;
        Text = "Mouse Trail";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        LoadSettings();
        x = Width / 2f;
        y = Height / 2f;
        timer.Interval = 15;
        timer.Tick += delegate { Redraw(); };
    }

    static string SettingsPath()
    {
        return Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "settings.json");
    }

    // Returns the saved number, or the fallback if it is missing or unreadable.
    static float ReadSetting(string json, string name, float fallback, float min, float max)
    {
        Match m = Regex.Match(json, "\"" + name + "\"\\s*:\\s*([0-9]+(\\.[0-9]+)?)");
        float value;
        if (!m.Success || !float.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out value)) return fallback;
        return Math.Max(min, Math.Min(max, value));
    }

    void LoadSettings()
    {
        try
        {
            if (!File.Exists(SettingsPath())) return;
            string json = File.ReadAllText(SettingsPath());
            trailMs = (int)ReadSetting(json, "trailMs", trailMs, 250, 5000);
            dotSize = (int)ReadSetting(json, "dotSize", dotSize, 1, 12);
            scale = ReadSetting(json, "speed", scale, 0.25f, 4f);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    void SaveSettings()
    {
        string json = String.Format(CultureInfo.InvariantCulture,
            "{{\r\n  \"trailMs\": {0},\r\n  \"dotSize\": {1},\r\n  \"speed\": {2}\r\n}}\r\n",
            trailMs, dotSize, scale);
        try { File.WriteAllText(SettingsPath(), json); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    long Now() { return clock.ElapsedTicks * 1000 / Stopwatch.Frequency; }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        RAWINPUTDEVICE[] device = new RAWINPUTDEVICE[1];
        device[0].UsagePage = 1;   // generic desktop
        device[0].Usage = 2;       // mouse
        device[0].Target = Handle;
        device[0].Flags = 0;
        if (!RegisterRawInputDevices(device, 1, (uint)Marshal.SizeOf(typeof(RAWINPUTDEVICE))))
        {
            MessageBox.Show("Could not register for raw mouse input.");
            Close();
            return;
        }
        Activate();
        LockCursor(true);
        timer.Start();
    }

    void LockCursor(bool on)
    {
        if (on) { Cursor.Clip = Bounds; Cursor.Position = new Point(Left + Width / 2, Top + Height / 2); Cursor.Hide(); }
        else { Cursor.Clip = Rectangle.Empty; Cursor.Show(); }
    }

    bool hidden = true;
    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        if (!hidden) return;
        hidden = false;
        LockCursor(false);
    }
    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (hidden) return;
        hidden = true;
        LockCursor(true);
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == 0x00FF) ReadInput(m.LParam);   // WM_INPUT
        base.WndProc(ref m);
    }

    void ReadInput(IntPtr handle)
    {
        int header = 8 + 2 * IntPtr.Size;
        uint size = 256;
        uint read = GetRawInputData(handle, 0x10000003, buffer, ref size, (uint)header);
        if (read == uint.MaxValue || Marshal.ReadInt32(buffer, 0) != 0) return;   // mouse only

        int flags = Marshal.ReadInt16(buffer, header);
        int buttons = Marshal.ReadInt16(buffer, header + 4);
        int dx = Marshal.ReadInt32(buffer, header + 12);
        int dy = Marshal.ReadInt32(buffer, header + 16);
        bool absolute = (flags & 1) != 0;           // tablets, VMs, remote desktop
        bool moved = absolute || dx != 0 || dy != 0;
        bool click = (buttons & 0x0015) != 0;       // left, right or middle pressed
        if (!moved && !click) return;

        long now = Now();
        if (moved) reports.Enqueue(now);
        if (!frozen)
        {
            if (absolute)
            {
                Point p = PointToClient(Cursor.Position);
                x = p.X; y = p.Y;
            }
            else
            {
                x = Math.Max(0, Math.Min(Width - 1, x + dx * scale));
                y = Math.Max(0, Math.Min(Height - 1, y + dy * scale));
            }
            Dot d = new Dot();
            d.X = x; d.Y = y; d.Time = now; d.Click = click;
            dots.Enqueue(d);
        }
        if (now - lastDraw >= 16) Redraw();   // keep drawing even when input floods the queue
    }

    void Redraw()
    {
        lastDraw = Now();
        Invalidate();
        Update();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        long now = Now();
        long trailNow = frozen ? frozenAt : now;
        while (dots.Count > 0 && trailNow - dots.Peek().Time > trailMs) dots.Dequeue();
        while (reports.Count > 0 && now - reports.Peek() > 500) reports.Dequeue();
        int hz = reports.Count * 2;
        if (hz > peak) peak = hz;

        List<RectangleF> normal = new List<RectangleF>();
        List<RectangleF> clicks = new List<RectangleF>();
        foreach (Dot d in dots)
        {
            float s = d.Click ? dotSize * 4 : dotSize;
            (d.Click ? clicks : normal).Add(new RectangleF(d.X - s / 2, d.Y - s / 2, s, s));
        }
        if (normal.Count > 0) e.Graphics.FillRectangles(Brushes.Lime, normal.ToArray());
        if (clicks.Count > 0) e.Graphics.FillRectangles(Brushes.Red, clicks.ToArray());

        string info = String.Format(
            "Reports/sec: {0}   Peak: {1}{2}\n" +
            "Trail: {3} ms   Dot: {4} px   Speed: {5:0.00}x\n" +
            "SPACE freeze | C clear | UP/DOWN trail | LEFT/RIGHT speed | +/- dot size | ESC quit",
            hz, peak, frozen ? "   [FROZEN]" : "", trailMs, dotSize, scale);
        e.Graphics.DrawString(info, font, Brushes.White, 20, 20);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        if (e.KeyCode == Keys.Escape) { Close(); return; }
        if (e.KeyCode == Keys.Space) { frozen = !frozen; frozenAt = Now(); if (!frozen) dots.Clear(); }
        if (e.KeyCode == Keys.C) { dots.Clear(); peak = 0; }
        if (e.KeyCode == Keys.Up) trailMs = Math.Min(5000, trailMs + 250);
        if (e.KeyCode == Keys.Down) trailMs = Math.Max(250, trailMs - 250);
        if (e.KeyCode == Keys.Right) scale = Math.Min(4f, scale + 0.25f);
        if (e.KeyCode == Keys.Left) scale = Math.Max(0.25f, scale - 0.25f);
        if (e.KeyCode == Keys.Oemplus || e.KeyCode == Keys.Add) dotSize = Math.Min(12, dotSize + 1);
        if (e.KeyCode == Keys.OemMinus || e.KeyCode == Keys.Subtract) dotSize = Math.Max(1, dotSize - 1);
        SaveSettings();
        Redraw();
    }

    protected override void OnFormClosed(FormClosedEventArgs e)
    {
        timer.Stop();
        Cursor.Clip = Rectangle.Empty;
        Cursor.Show();
        Marshal.FreeHGlobal(buffer);
        base.OnFormClosed(e);
    }

    [STAThread]
    static void Main() { Start(); }

    public static void Start()
    {
        SetProcessDPIAware();
        Application.Run(new MouseTrail());
    }
}
