// OpenXBDM-Monitor - shows the load, memory, temperatures, threads and modules of an Xbox 360
// that runs the OpenXBDM fork with the perfinfo command. Authors: bobber360 & Claude
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyInformationalVersion("1.0.1")]

// One connection to XBDM: text commands over TCP port 730
class Xbdm : IDisposable
{
    readonly TcpClient tcp = new TcpClient();
    readonly Stream stream, reader;

    public Xbdm(string host)
    {
        IAsyncResult r = tcp.BeginConnect(host, 730, null, null);
        if (!r.AsyncWaitHandle.WaitOne(3000)) { tcp.Close(); throw new IOException(L.T("a konzol nem válaszol", "the console doesn't answer")); }
        tcp.EndConnect(r);
        tcp.ReceiveTimeout = tcp.SendTimeout = 5000;
        tcp.NoDelay = true;
        stream = tcp.GetStream();
        reader = new BufferedStream(stream, 65536);
        if (!Line().StartsWith("201")) throw new IOException(L.T("a konzol elutasította a kapcsolatot", "the console refused the connection"));
    }

    string Line()
    {
        StringBuilder s = new StringBuilder();
        for (;;)
        {
            int c = reader.ReadByte();
            if (c < 0) throw new IOException(L.T("megszakadt a kapcsolat", "the connection was lost"));
            if (c == '\n') return s.ToString();
            if (c != '\r') s.Append((char)c);
        }
    }

    // The answer without its status code: one line, or all lines of a list. NULL if the command failed.
    public List<string> Send(string command)
    {
        byte[] b = Encoding.ASCII.GetBytes(command + "\r\n");
        stream.Write(b, 0, b.Length);
        string s = Line();
        List<string> lines = new List<string>();
        if (s.StartsWith("202"))
            while ((s = Line()) != ".") lines.Add(s);
        else if (s.StartsWith("200"))
            lines.Add(s.Substring(Math.Min(5, s.Length)));
        else
            return null;
        return lines;
    }

    // Stops the game for a moment and reads the picture that is on the screen
    public Shot Screenshot()
    {
        tcp.ReceiveTimeout = 15000;
        try
        {
            byte[] b = Encoding.ASCII.GetBytes("screenshot\r\n");
            stream.Write(b, 0, b.Length);
            string s = Line();
            if (!s.StartsWith("203")) return null;
            s = Line();
            Shot shot = new Shot();
            shot.Width = (int)Number(s, "width");
            shot.Height = (int)Number(s, "height");
            shot.TenBit = (Number(s, "format") & 0x3F) != 6;   // XBDM reports 8 bit (6) or 10 bit colors
            long size = Number(s, "framebuffersize");
            if (size <= 0 || size > 64 << 20) throw new IOException(L.T("hibás képméret", "wrong picture size"));
            shot.Raw = new byte[size];
            for (int at = 0; at < size; )
            {
                int n = reader.Read(shot.Raw, at, (int)size - at);
                if (n <= 0) throw new IOException(L.T("megszakadt a kapcsolat", "the connection was lost"));
                at += n;
            }
            return shot;
        }
        finally { tcp.ReceiveTimeout = 5000; }
    }

    public void Dispose() { tcp.Close(); }

    public static string Text(string line, string key)
    {
        Match m = Regex.Match(line, @"(?:^|\s)" + key + "=(?:\"([^\"]*)\"|(\\S+))");
        return !m.Success ? null : m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value;
    }

    public static long Number(string line, string key)
    {
        string s = Text(line, key);
        long n;
        if (s == null) return -1;
        if (s.StartsWith("0x")) return long.TryParse(s.Substring(2), NumberStyles.HexNumber, null, out n) ? n : -1;
        return long.TryParse(s, out n) ? n : -1;
    }

    // Asks every network card which consoles are there: a broadcast only leaves through one of
    // them, which is the wrong one when the console hangs directly on a cable. Returns the first
    // address, or NULL.
    public static string Find()
    {
        List<Socket> sockets = new List<Socket>();
        try
        {
            foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
            {
                if (card.OperationalStatus != OperationalStatus.Up) continue;
                foreach (UnicastIPAddressInformation a in card.GetIPProperties().UnicastAddresses)
                {
                    if (a.Address.AddressFamily != AddressFamily.InterNetwork) continue;
                    Socket s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                    sockets.Add(s);
                    try
                    {
                        s.EnableBroadcast = true;
                        s.Bind(new IPEndPoint(a.Address, 0));
                        s.SendTo(new byte[] { 3, 0 }, new IPEndPoint(IPAddress.Broadcast, 730));
                    }
                    catch (SocketException) { }    // this card can't, the others may
                }
            }
            byte[] answer = new byte[300];
            for (int i = 0; i < 20; i++)           // 2 seconds
            {
                foreach (Socket s in sockets)
                {
                    try
                    {
                        if (!s.IsBound || s.Available == 0) continue;
                        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
                        if (s.ReceiveFrom(answer, ref from) >= 2 && answer[0] == 2) return ((IPEndPoint)from).Address.ToString();
                    }
                    catch (SocketException) { }
                }
                Thread.Sleep(100);
            }
            return null;
        }
        finally { foreach (Socket s in sockets) s.Close(); }
    }
}

// Language and settings, kept in %APPDATA%\OpenXBDM-Monitor.txt: language, address
static class L
{
    public static bool Hungarian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "hu";
    public static string Address = "";
    static readonly string file = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenXBDM-Monitor.txt");

    public static string T(string hungarian, string english) { return Hungarian ? hungarian : english; }

    public static void Load()
    {
        try
        {
            string[] s = File.ReadAllLines(file);
            if (s.Length < 2) return;
            Hungarian = s[0] == "hu";
            Address = s[1];
        }
        catch (IOException) { }                    // first start
        catch (UnauthorizedAccessException) { }
    }

    public static void Save()
    {
        try { File.WriteAllLines(file, new string[] { Hungarian ? "hu" : "en", Address }); }
        catch (IOException) { }                    // only a convenience
        catch (UnauthorizedAccessException) { }
    }
}

// A raw picture of the console: 4 bytes per pixel, in the GPU's tiled order
class Shot
{
    public int Width, Height;
    public int Shown;                                // the drawn width if the console tells it, or 0
    public bool TenBit;
    public byte[] Raw;

    // Index of the pixel x, y in a tiled surface with 4 byte pixels
    public static int Tiled(int x, int y, int width)
    {
        int macro = ((x >> 5) + (y >> 5) * ((width + 31) >> 5)) << 9;
        int micro = ((x & 7) + ((y & 6) << 2)) << 2;
        int o = macro + ((micro & ~15) << 1) + (micro & 15) + ((y & 8) << 5) + ((y & 1) << 4);
        return (((o & ~511) << 3) + ((o & 448) << 2) + (o & 63) + ((y & 16) << 7) +
                ((((y & 8) >> 2) + (x >> 3) & 3) << 6)) >> 2;
    }

    static uint Swap(uint v) { return v << 24 | (v & 0xFF00) << 8 | v >> 8 & 0xFF00 | v >> 24; }

    int ToRgb(uint v, bool swapBytes, bool swapRedBlue)
    {
        if (swapBytes) v = Swap(v);
        uint r, g, b;
        if (TenBit) { r = v >> 22 & 255; g = v >> 12 & 255; b = v >> 2 & 255; }
        else { r = v >> 16 & 255; g = v >> 8 & 255; b = v & 255; }
        if (swapRedBlue) { uint t = r; r = b; b = t; }
        return (int)(0xFF000000 | r << 16 | g << 8 | b);
    }

    int Difference(uint a, uint b, bool swapBytes)
    {
        int x = ToRgb(a, swapBytes, false), y = ToRgb(b, swapBytes, false), sum = 0;
        for (int shift = 0; shift < 24; shift += 8) sum += Math.Abs((x >> shift & 255) - (y >> shift & 255));
        return sum;
    }

    // The console doesn't tell the byte order. The right one gives the smoother picture;
    // with 8 bit colors, the unused byte is the same in every pixel.
    bool BigEndian(uint[] p)
    {
        if (!TenBit)
        {
            bool first = true, last = true;
            foreach (uint v in p) { first &= (v & 255) == (p[0] & 255); last &= v >> 24 == p[0] >> 24; }
            return first && !last;
        }
        long little = 0, big = 0;
        for (int i = 1; i < p.Length; i += 7)
        {
            if (i % Width == 0) continue;
            little += Difference(p[i], p[i - 1], false);
            big += Difference(p[i], p[i - 1], true);
        }
        return big < little;
    }

    // The console reports the width rounded up to 32, so with a width like 1200 the right edge is
    // memory that was never drawn: almost only pure black and white. Returns the drawn width.
    int DrawnWidth(int[] rgb)
    {
        if (Shown > 0) return Shown;
        int pad = 0;
        for (; pad < 32 && pad < Width; pad++)
        {
            int plain = 0;
            for (int y = 0; y < Height; y++)
            {
                int v = rgb[y * Width + Width - 1 - pad] & 0xFFFFFF;
                if (v == 0 || v == 0xFFFFFF) plain++;
            }
            if (plain < Height * 9 / 10) break;
        }
        return Width % 32 == 0 && pad < 32 && pad % 8 == 0 ? Width - pad : Width;
    }

    public Bitmap ToBitmap(bool swapRedBlue)
    {
        if (Width <= 0 || Height <= 0 || Width > 4096 || Height > 4096) throw new IOException(L.T("hibás képméret", "wrong picture size"));
        uint[] p = new uint[Width * Height];
        for (int y = 0; y < Height; y++)
            for (int x = 0; x < Width; x++)
            {
                int at = Tiled(x, y, Width) * 4;
                if (at + 4 <= Raw.Length) p[y * Width + x] = BitConverter.ToUInt32(Raw, at);
            }
        bool swapBytes = BigEndian(p);
        int[] rgb = new int[p.Length];
        for (int i = 0; i < p.Length; i++) rgb[i] = ToRgb(p[i], swapBytes, swapRedBlue);
        int drawn = DrawnWidth(rgb);
        Bitmap bitmap = new Bitmap(drawn, Height, PixelFormat.Format32bppRgb);
        BitmapData d = bitmap.LockBits(new Rectangle(0, 0, drawn, Height), ImageLockMode.WriteOnly, bitmap.PixelFormat);
        for (int y = 0; y < Height; y++) Marshal.Copy(rgb, y * Width, new IntPtr(d.Scan0.ToInt64() + (long)y * d.Stride), drawn);
        bitmap.UnlockBits(d);
        return bitmap;
    }
}

static class Look
{
    public static readonly Color Back = Color.FromArgb(24, 26, 31), Side = Color.FromArgb(17, 19, 23),
        Card = Color.FromArgb(34, 37, 44), Track = Color.FromArgb(52, 56, 66), Text = Color.FromArgb(232, 234, 238),
        Dim = Color.FromArgb(145, 151, 163), Green = Color.FromArgb(124, 196, 68), Blue = Color.FromArgb(78, 165, 240),
        Orange = Color.FromArgb(240, 165, 60), Red = Color.FromArgb(228, 84, 76);

    public static Color Load(int percent) { return percent >= 90 ? Red : percent >= 70 ? Orange : Green; }

    [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
    static extern int SetWindowTheme(IntPtr window, string app, string ids);
    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

    // Dark scroll bars and title bar. Older Windows versions don't have them, that is fine.
    public static void Dark(Control c)
    {
        c.HandleCreated += delegate
        {
            try
            {
                int on = 1;
                if (c is Form) DwmSetWindowAttribute(c.Handle, 20, ref on, 4);
                else SetWindowTheme(c.Handle, "DarkMode_Explorer", null);
            }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
        };
    }

    public static void Round(Graphics g, Color color, RectangleF r, float radius)
    {
        if (r.Width <= 0) return;
        float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
        using (GraphicsPath path = new GraphicsPath())
        using (Brush b = new SolidBrush(color))
        {
            path.AddArc(r.X, r.Y, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            g.FillPath(b, path);
        }
    }

    public static Button Button(string text, int width)
    {
        Button b = new Button();
        b.Text = text;
        b.Size = new Size(width, 32);
        b.FlatStyle = FlatStyle.Flat;
        b.FlatAppearance.BorderSize = 0;
        b.BackColor = Track;
        b.ForeColor = Text;
        return b;
    }
}

// The last answer of the console, and the history for the graph
class Data
{
    public const int Points = 300;
    public bool Connected, HasPerf;
    public string Title = "-";
    public int Cpu = -1, Gpu = -1;
    public int[] Hw = { -1, -1, -1, -1, -1, -1 };
    public long TotalKb = -1, FreeKb = -1, Width = -1, Height = -1;
    public long[] Temps = { -1, -1, -1, -1 };
    public readonly List<int> CpuHistory = new List<int>(), GpuHistory = new List<int>();

    // Old numbers must not look like live ones
    public void Clear()
    {
        HasPerf = false;
        Title = "-";
        Cpu = Gpu = -1;
        for (int i = 0; i < 6; i++) Hw[i] = -1;
        for (int i = 0; i < 4; i++) Temps[i] = -1;
        TotalKb = FreeKb = Width = Height = -1;
    }

    public void Set(string p)
    {
        int sum = 0, found = 0;
        for (int i = 0; i < 6; i++)
        {
            Hw[i] = (int)Xbdm.Number(p, "hw" + i);
            if (Hw[i] >= 0) { sum += Hw[i]; found++; }
        }
        Cpu = found > 0 ? sum / found : -1;
        Gpu = (int)Xbdm.Number(p, "gpu");
        TotalKb = Xbdm.Number(p, "totalkb");
        FreeKb = Xbdm.Number(p, "freekb");
        Width = Xbdm.Number(p, "width");
        Height = Xbdm.Number(p, "height");
        string[] keys = { "cputemp", "gputemp", "edramtemp", "boardtemp" };
        for (int i = 0; i < 4; i++) Temps[i] = Xbdm.Number(p, keys[i]);
        if (Cpu < 0) return;
        CpuHistory.Add(Cpu);
        GpuHistory.Add(Math.Max(Gpu, 0));
        if (CpuHistory.Count > Points) { CpuHistory.RemoveAt(0); GpuHistory.RemoveAt(0); }
    }
}

// Average, 1% low and maximum of about 20 seconds of frames
class FpsLog
{
    public const int WindowMs = 20000;
    public double Average, Low, Max;                 // of the last full window
    public double Now;                               // of the last Add, 0 if it had no frames
    readonly List<int> ms = new List<int>();
    readonly long[] load = new long[7];              // the six hardware threads, then the GPU
    int sum, loads;

    public void Clear() { ms.Clear(); sum = 0; Now = 0; ClearLoad(); }

    void ClearLoad() { Array.Clear(load, 0, 7); loads = 0; }

    public void AddLoad(string perfinfo)
    {
        if (Xbdm.Number(perfinfo, "gpu") < 0) return;          // nothing measured yet
        for (int i = 0; i < 7; i++) load[i] += Math.Max(Xbdm.Number(perfinfo, i < 6 ? "hw" + i : "gpu"), 0);
        loads++;
    }

    // Averages since the last call: the GPU and the busiest thread, to see what held the fps back
    public string[] TakeLoad()
    {
        int busy = 0;
        for (int i = 1; i < 6; i++) if (load[i] > load[busy]) busy = i;
        string[] s = loads == 0 ? new string[] { "-", "-" } :
            new string[] { load[6] / loads + "%", L.T("Szál ", "Thread ") + busy + ": " + load[busy] / loads + "%" };
        ClearLoad();
        return s;
    }

    // The answer of "frames". Returns TRUE when a window is full.
    public bool Add(string hex)
    {
        int count = 0, time = 0, v;
        foreach (string s in hex.Split(new char[] { ' ' }, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!int.TryParse(s, NumberStyles.HexNumber, null, out v) || v <= 0) continue;
            ms.Add(v);
            count++;
            time += v;
        }
        sum += time;
        Now = count > 0 ? count * 1000.0 / time : 0;
        if (sum < WindowMs) return false;

        Average = ms.Count * 1000.0 / sum;
        Max = 0;                                     // the best second: one frame alone would only show the timer's rounding
        for (int first = 0, last = 0, t = 0; last < ms.Count; last++)
        {
            t += ms[last];
            while (t - ms[first] >= 1000) t -= ms[first++];
            if (t >= 1000) Max = Math.Max(Max, (last - first + 1) * 1000.0 / t);
        }
        ms.Sort();
        int slow = Math.Max(ms.Count / 100, 1), slowTime = 0;      // the slowest 1% of the frames
        for (int i = ms.Count - slow; i < ms.Count; i++) slowTime += ms[i];
        Low = slow * 1000.0 / slowTime;
        ms.Clear();
        sum = 0;
        return true;
    }
}

class View : Control
{
    protected readonly Data data;
    protected readonly Font Big = new Font("Segoe UI Semibold", 20), Small = new Font("Segoe UI", 9),
        Middle = new Font("Segoe UI Semibold", 11);

    public View(Data d)
    {
        data = d;
        DoubleBuffered = true;
        ResizeRedraw = true;
        BackColor = Look.Back;
    }

    protected static void Write(Graphics g, string s, Font f, Color c, RectangleF r, StringAlignment a)
    {
        using (Brush b = new SolidBrush(c))
        using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
        {
            sf.Alignment = a;
            sf.LineAlignment = StringAlignment.Center;
            sf.Trimming = StringTrimming.EllipsisPath;
            g.DrawString(s, f, b, r, sf);
        }
    }
}

class InfoView : View
{
    public InfoView(Data d) : base(d) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        const int gap = 14;
        float w = Width, third = (w - 2 * gap) / 3;

        Look.Round(g, Look.Card, new RectangleF(0, 0, w, 58), 8);
        Write(g, L.T("FUTÓ PROGRAM", "RUNNING PROGRAM"), Small, Look.Dim, new RectangleF(16, 7, w - 200, 18), StringAlignment.Near);
        Write(g, data.Title, Middle, Look.Text, new RectangleF(16, 26, w - 200, 24), StringAlignment.Near);
        Write(g, L.T("KÉP FELBONTÁSA", "PICTURE SIZE"), Small, Look.Dim, new RectangleF(w - 176, 7, 160, 18), StringAlignment.Far);
        Write(g, data.Width > 0 ? data.Width + " × " + data.Height : "-", Middle, Look.Text, new RectangleF(w - 176, 26, 160, 24), StringAlignment.Far);

        float top = 58 + gap;
        Gauge(g, new RectangleF(0, top, third, 170), "CPU", data.Cpu, Look.Green, data.Cpu < 0 ? "" : L.T("6 szál átlaga", "average of 6 threads"));
        Gauge(g, new RectangleF(third + gap, top, third, 170), "GPU", data.Gpu, Look.Blue, data.Gpu < 0 ? "" : L.T("rajzolási idő", "time spent drawing"));
        bool memory = data.TotalKb > 0 && data.FreeKb >= 0;
        Gauge(g, new RectangleF(2 * (third + gap), top, third, 170), L.T("MEMÓRIA", "MEMORY"),
            memory ? (int)((data.TotalKb - data.FreeKb) * 100 / data.TotalKb) : -1, Look.Orange,
            memory ? (data.TotalKb - data.FreeKb) / 1024 + " / " + data.TotalKb / 1024 + L.T(" MB,  szabad: ", " MB,  free: ") + data.FreeKb / 1024 + " MB" : "");

        top += 170 + gap;
        Look.Round(g, Look.Card, new RectangleF(0, top, w, 172), 8);
        Write(g, L.T("CPU SZÁLAK", "CPU THREADS"), Small, Look.Dim, new RectangleF(16, top + 8, w - 32, 18), StringAlignment.Near);
        for (int i = 0; i < 6; i++)
        {
            float y = top + 32 + i * 22;
            int v = data.Hw[i];
            Write(g, L.T("Szál ", "Thread ") + i, Small, Look.Text, new RectangleF(16, y, 60, 20), StringAlignment.Near);
            RectangleF bar = new RectangleF(80, y + 6, w - 80 - 70, 8);
            Look.Round(g, Look.Track, bar, 4);
            if (v > 0) Look.Round(g, Look.Load(v), new RectangleF(bar.X, bar.Y, Math.Max(bar.Width * v / 100, 8), 8), 4);
            Write(g, v < 0 ? "-" : v + "%", Small, Look.Text, new RectangleF(w - 66, y, 50, 20), StringAlignment.Far);
        }

        top += 172 + gap;
        string[] names = { "CPU", "GPU", "eDRAM", L.T("Alaplap", "Board") };
        float quarter = (w - 3 * gap) / 4;
        for (int i = 0; i < 4; i++)
        {
            RectangleF r = new RectangleF(i * (quarter + gap), top, quarter, 70);
            long t = data.Temps[i];
            Look.Round(g, Look.Card, r, 8);
            Write(g, names[i] + L.T(" HŐFOK", " TEMP"), Small, Look.Dim, new RectangleF(r.X + 16, top + 8, quarter - 20, 18), StringAlignment.Near);
            Write(g, t < 0 ? "-" : (t / 10.0).ToString("0.0") + " °C", Middle, t >= 800 ? Look.Red : Look.Text,
                new RectangleF(r.X + 16, top + 32, quarter - 20, 26), StringAlignment.Near);
        }
        if (data.Connected && !data.HasPerf)
            Write(g, L.T("Ez az XBDM nem ismeri a perfinfo parancsot, ezért nincs mérés.", "This XBDM has no perfinfo command, so nothing can be measured."), Small, Look.Orange,
                new RectangleF(0, top + 74, w, 22), StringAlignment.Near);
    }

    void Gauge(Graphics g, RectangleF r, string name, int percent, Color color, string note)
    {
        Look.Round(g, Look.Card, r, 8);
        Write(g, name, Small, Look.Dim, new RectangleF(r.X + 16, r.Y + 8, r.Width - 32, 18), StringAlignment.Near);
        RectangleF ring = new RectangleF(r.X + r.Width / 2 - 52, r.Y + 30, 104, 104);
        using (Pen track = new Pen(Look.Track, 10)) g.DrawArc(track, ring, 135, 270);
        if (percent > 0)
            using (Pen pen = new Pen(color, 10)) g.DrawArc(pen, ring, 135, 270 * percent / 100f);
        Write(g, percent < 0 ? "-" : percent + "%", Big, Look.Text, ring, StringAlignment.Center);
        Write(g, note, Small, Look.Dim, new RectangleF(r.X + 4, r.Bottom - 30, r.Width - 8, 20), StringAlignment.Center);
    }
}

class GraphView : View
{
    public GraphView(Data d) : base(d) { }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Look.Round(g, Look.Card, new RectangleF(0, 0, Width, Height), 8);
        RectangleF r = new RectangleF(54, 48, Width - 74, Height - 84);
        Write(g, "CPU  " + (data.Cpu < 0 ? "-" : data.Cpu + "%"), Middle, Look.Green, new RectangleF(54, 10, 130, 28), StringAlignment.Near);
        Write(g, "GPU  " + (data.Gpu < 0 ? "-" : data.Gpu + "%"), Middle, Look.Blue, new RectangleF(190, 10, 130, 28), StringAlignment.Near);
        using (Pen grid = new Pen(Look.Track))
            for (int i = 0; i <= 4; i++)
            {
                float y = r.Y + r.Height * i / 4;
                g.DrawLine(grid, r.X, y, r.Right, y);
                Write(g, 100 - i * 25 + "%", Small, Look.Dim, new RectangleF(4, y - 10, 44, 20), StringAlignment.Far);
            }
        Write(g, L.T("az utolsó kb. 5 perc", "about the last 5 minutes"), Small, Look.Dim, new RectangleF(r.X, r.Bottom + 8, r.Width, 20), StringAlignment.Far);
        Line(g, r, data.CpuHistory, Look.Green);
        Line(g, r, data.GpuHistory, Look.Blue);
    }

    static void Line(Graphics g, RectangleF r, List<int> v, Color color)
    {
        if (v.Count < 2) return;
        PointF[] p = new PointF[v.Count];
        for (int i = 0; i < p.Length; i++)
            p[i] = new PointF(r.Right - (v.Count - 1 - i) * r.Width / (Data.Points - 1), r.Bottom - r.Height * v[i] / 100);
        using (Pen pen = new Pen(color, 2)) g.DrawLines(pen, p);
    }
}

class FpsGraph : View
{
    readonly List<double> fps = new List<double>();  // one a second

    public FpsGraph(Data d) : base(d) { }

    public void Add(double v)
    {
        fps.Add(v);
        if (fps.Count > Data.Points) fps.RemoveAt(0);
        Invalidate();
    }

    public void Clear() { fps.Clear(); Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Look.Round(g, Look.Card, new RectangleF(0, 0, Width, Height - 12), 8);
        double top = 0;
        foreach (double v in fps) top = Math.Max(top, v);
        int scale = top <= 32 ? 30 : top <= 63 ? 60 : 120;          // a little above 30 or 60 is only rounding
        RectangleF r = new RectangleF(44, 14, Width - 60, Height - 44);
        using (Pen grid = new Pen(Look.Track))
            for (int i = 0; i <= 2; i++)
            {
                float y = r.Y + r.Height * i / 2;
                g.DrawLine(grid, r.X, y, r.Right, y);
                Write(g, (scale - scale * i / 2).ToString(), Small, Look.Dim, new RectangleF(0, y - 10, 38, 20), StringAlignment.Far);
            }
        if (fps.Count < 2) return;
        PointF[] p = new PointF[fps.Count];
        for (int i = 0; i < p.Length; i++)
            p[i] = new PointF(r.Right - (p.Length - 1 - i) * r.Width / (Data.Points - 1),
                r.Bottom - r.Height * (float)Math.Min(fps[i] / scale, 1));
        using (Pen pen = new Pen(Look.Green, 2)) g.DrawLines(pen, p);
    }
}

class DarkList : ListView, System.Collections.IComparer
{
    int sortColumn = -1;
    bool descending;

    // A click on a header sorts by it, the next click turns the order. Numbers start with the largest.
    protected override void OnColumnClick(ColumnClickEventArgs e)
    {
        long n;
        SortBy(e.Column, e.Column == sortColumn ? !descending : Items.Count > 0 && Number(Items[0].SubItems[e.Column].Text, out n));
        base.OnColumnClick(e);
    }

    public void SortBy(int column, bool down)
    {
        sortColumn = column;
        descending = down;
        if (ListViewItemSorter == null) ListViewItemSorter = this;   // sorts too
        else Sort();
        Invalidate(true);
    }

    public const int CpuColumn = 1;

    // Load by item name. Returns FALSE if something runs that is not in the list yet.
    public bool SetCpu(Dictionary<string, int> load)
    {
        int found = 0;
        BeginUpdate();
        foreach (ListViewItem item in Items)
        {
            int v;
            if (load.TryGetValue(item.Name, out v)) found++;
            string text = v.ToString();
            if (item.SubItems[CpuColumn].Text != text) item.SubItems[CpuColumn].Text = text;
        }
        if (sortColumn == CpuColumn) Sort();
        EndUpdate();
        return found == load.Count;
    }

    static bool Number(string s, out long n)
    {
        return s.StartsWith("0x") ? long.TryParse(s.Substring(2), NumberStyles.HexNumber, null, out n) : long.TryParse(s, out n);
    }

    public int Compare(object a, object b)
    {
        string x = ((ListViewItem)a).SubItems[sortColumn].Text, y = ((ListViewItem)b).SubItems[sortColumn].Text;
        long i, j;
        int c = Number(x, out i) && Number(y, out j) ? i.CompareTo(j) : string.Compare(x, y, StringComparison.OrdinalIgnoreCase);
        if (c == 0) return string.CompareOrdinal(((ListViewItem)a).Name, ((ListViewItem)b).Name);
        return descending ? -c : c;
    }

    public DarkList(params string[] columns)
    {
        DoubleBuffered = true;
        Dock = DockStyle.Fill;
        View = System.Windows.Forms.View.Details;
        FullRowSelect = true;
        BorderStyle = BorderStyle.None;
        BackColor = Look.Card;
        ForeColor = Look.Text;
        OwnerDraw = true;
        foreach (string c in columns) Columns.Add(c.Split(':')[0], int.Parse(c.Split(':')[1]));
        DrawItem += delegate(object o, DrawListViewItemEventArgs e) { e.DrawDefault = true; };
        DrawSubItem += delegate(object o, DrawListViewSubItemEventArgs e) { e.DrawDefault = true; };
        DrawColumnHeader += delegate(object o, DrawListViewColumnHeaderEventArgs e)
        {
            using (Brush b = new SolidBrush(Look.Side)) e.Graphics.FillRectangle(b, e.Bounds);
            TextRenderer.DrawText(e.Graphics, e.Header.Text + (e.ColumnIndex != sortColumn ? "" : descending ? "  ▼" : "  ▲"), Font, Rectangle.Inflate(e.Bounds, -6, 0), Look.Dim,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
        };
        Look.Dark(this);
    }

    // The last column fills the rest, or Windows paints a white header there
    protected override void OnResize(EventArgs e)
    {
        base.OnResize(e);
        if (Columns.Count == 0) return;
        int used = 0;
        for (int i = 0; i < Columns.Count - 1; i++) used += Columns[i].Width;
        Columns[Columns.Count - 1].Width = Math.Max(ClientSize.Width - used, 80);
    }

    public static ListViewItem Item(string name, params string[] texts)
    {
        ListViewItem item = new ListViewItem(texts);
        item.Name = name;
        return item;
    }

    public void Fill(List<ListViewItem> items)
    {
        BeginUpdate();
        Items.Clear();
        Items.AddRange(items.ToArray());
        EndUpdate();
    }
}

struct Module
{
    public string Name;
    public long Base, Size;
}

class MainForm : Form
{
    readonly Data data;
    readonly TextBox address = new TextBox();
    readonly Button connect = Look.Button(L.T("Csatlakozás", "Connect"), 176);
    readonly Label state = new Label(), heading = new Label(), program = new Label(), shotNote = new Label();
    readonly Panel side = new Panel(), content = new Panel();
    readonly List<Button> menu = new List<Button>();
    readonly List<Control> pages = new List<Control>();
    readonly Button refresh = Look.Button(L.T("Frissítés", "Refresh"), 110), restart = Look.Button("Cold restart", 176),
        home = Look.Button(L.T("Vissza a dashboardra", "Back to dashboard"), 176);
    readonly Button take = Look.Button(L.T("Kép készítése", "Take picture"), 130), save = Look.Button(L.T("Mentés...", "Save..."), 100), copy = Look.Button(L.T("Másolás", "Copy"), 100);
    readonly CheckBox redBlue = new CheckBox();
    readonly PictureBox picture = new PictureBox();
    readonly DarkList threads = new DarkList(L.T("Azonosító:78", "ID:78"), "CPU %:80", L.T("Név:145", "Name:145"),
        L.T("Modul:125", "Module:125"), L.T("Hardverszál:82", "HW thread:82"), L.T("Prioritás:68", "Priority:68"), L.T("Áll:60", "Suspended:78"), L.T("Kezdőcím:80", "Start address:80"));
    readonly DarkList modules = new DarkList(L.T("Név:260", "Name:260"), "CPU %:90", L.T("Cím:130", "Address:130"), L.T("Méret (KB):110", "Size (KB):110"));
    readonly DarkList fpsList = new DarkList(L.T("Idő:68", "Time:68"), "Program:150", L.T("Átlag:60", "Average:64"), "1% low:62", "Max:60",
        "GPU:55", L.T("Legterheltebb szál:130", "Busiest thread:120"), L.T("Megjegyzés:100", "Note:100"));
    readonly Button logFps = Look.Button("", 150), saveFps = Look.Button(L.T("Mentés...", "Save..."), 100),
        copyFps = Look.Button(L.T("Másolás", "Copy"), 100), clearFps = Look.Button(L.T("Törlés", "Clear"), 100);
    readonly Label fpsNote = new Label();
    readonly TextBox remark = new TextBox();
    readonly FpsGraph fpsGraph;
    volatile string remarkText = "";                // what the worker thread sees of it
    string lastRemark = "";                          // only for the worker thread
    readonly FpsLog fpsLog = new FpsLog();           // only for the worker thread
    volatile bool logging;
    readonly Queue<Action<Xbdm>> jobs = new Queue<Action<Xbdm>>();
    Shot shot;
    Thread worker;
    volatile bool stop;
    volatile int changedAt;                          // when another program started
    volatile bool readLater;
    List<Module> ranges;                             // only for the worker thread, like the next two
    string titleFile = "", titleName;                // titleName: NULL until it was asked
    readonly Dictionary<string, string> owners = new Dictionary<string, string>();   // thread -> module
    volatile int page;
    int lastRead;
    public bool Reopen;                              // closed only to change the language

    public MainForm(Data d)
    {
        data = d;
        fpsGraph = new FpsGraph(d);
        Text = "OpenXBDM Monitor";
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);   // the one build.bat puts in
        Font = new Font("Segoe UI", 9);
        AutoScaleMode = AutoScaleMode.None;
        BackColor = Look.Back;
        ForeColor = Look.Text;
        ClientSize = new Size(980, 640);
        MinimumSize = new Size(860, 660);
        Look.Dark(this);

        side.Dock = DockStyle.Left;
        side.Width = 200;
        side.BackColor = Look.Side;
        content.Dock = DockStyle.Fill;
        content.Padding = new Padding(20, 60, 20, 20);
        heading.SetBounds(18, 14, 260, 34);
        heading.Font = new Font("Segoe UI Semibold", 15);
        content.Controls.Add(heading);
        program.SetBounds(content.Width - 440, 14, 420, 34);
        program.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        program.TextAlign = ContentAlignment.TopRight;
        program.AutoEllipsis = true;
        program.Font = heading.Font;
        content.Controls.Add(program);
        Controls.Add(content);
        Controls.Add(side);

        Label logo = new Label();
        logo.Text = "OpenXBDM Monitor";
        logo.Font = new Font("Segoe UI Semibold", 12);
        logo.ForeColor = Look.Green;
        logo.SetBounds(12, 16, 180, 28);
        side.Controls.Add(logo);
        Label version = new Label();
        version.Text = "v" + Application.ProductVersion;
        version.ForeColor = Look.Dim;
        version.SetBounds(13, 42, 180, 16);
        side.Controls.Add(version);

        AddPage(L.T("Konzol infó", "Console info"), new InfoView(data));
        AddPage(L.T("Grafikon", "Graph"), new GraphView(data));
        AddPage(L.T("Szálak", "Threads"), threads);
        AddPage(L.T("Modulok", "Modules"), modules);
        AddPage(L.T("Képernyőkép", "Screenshot"), ShotPage());
        AddPage(L.T("Extrák", "Extras"), ExtrasPage());

        refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        refresh.Location = new Point(content.Width - 130, 14);
        refresh.Click += delegate { ReadPage(); };
        content.Controls.Add(refresh);
        refresh.BringToFront();

        Panel bottom = new Panel();
        bottom.Dock = DockStyle.Bottom;
        bottom.Height = 272;
        home.Location = new Point(12, 0);
        home.Click += delegate { Home(); };
        restart.Location = new Point(12, 40);
        restart.ForeColor = Look.Red;
        restart.Click += delegate { ColdRestart(); };
        Label ip = new Label();
        ip.Text = L.T("IP-cím (üresen megkeresi)", "IP address (empty: search)");
        ip.ForeColor = Look.Dim;
        ip.SetBounds(10, 88, 180, 18);
        address.SetBounds(12, 108, 176, 24);
        address.BorderStyle = BorderStyle.FixedSingle;
        address.BackColor = Look.Card;
        address.ForeColor = Look.Text;
        connect.Location = new Point(12, 140);
        connect.BackColor = Color.FromArgb(70, 118, 34);
        connect.Click += delegate { if (worker == null) Start(); else stop = true; };
        state.SetBounds(10, 180, 184, 50);
        state.ForeColor = Look.Dim;
        state.Text = L.T("Nincs csatlakozva", "Not connected");
        bottom.Controls.AddRange(new Control[] { home, restart, ip, address, connect, state });
        bottom.Controls.Add(Language("Magyar", true, 12));
        bottom.Controls.Add(Language("English", false, 102));
        side.Controls.Add(bottom);

        AcceptButton = connect;
        address.Text = L.Address;
        FormClosing += delegate { stop = true; L.Save(); };
        threads.SortBy(DarkList.CpuColumn, true);
        Open(0);
        Online(false);
    }

    Button Language(string name, bool hungarian, int x)
    {
        Button b = Look.Button(name, 86);
        b.SetBounds(x, 232, 86, 28);
        b.ForeColor = L.Hungarian == hungarian ? Look.Green : Look.Dim;
        b.Click += delegate
        {
            if (L.Hungarian == hungarian) return;
            L.Hungarian = hungarian;
            L.Address = address.Text.Trim();
            Reopen = true;
            Close();
        };
        return b;
    }

    void AddPage(string name, Control c)
    {
        int index = pages.Count;
        c.Dock = DockStyle.Fill;
        c.Visible = false;
        content.Controls.Add(c);
        pages.Add(c);
        Button b = Look.Button("   " + name, 200);
        b.SetBounds(0, 60 + index * 42, 200, 42);
        b.TextAlign = ContentAlignment.MiddleLeft;
        b.Font = new Font("Segoe UI", 10);
        b.Click += delegate { Open(index); };
        menu.Add(b);
        side.Controls.Add(b);
    }

    Control ExtrasPage()
    {
        Panel p = new Panel(), bar = new Panel();
        bar.Dock = DockStyle.Top;
        bar.Height = 78;
        saveFps.Location = new Point(158, 0);
        copyFps.Location = new Point(266, 0);
        clearFps.Location = new Point(374, 0);
        fpsNote.SetBounds(484, 8, 250, 20);
        fpsNote.ForeColor = Look.Dim;
        Label remarkLabel = new Label();
        remarkLabel.Text = L.T("Megjegyzés a sorokhoz:", "Note for the lines:");
        remarkLabel.ForeColor = Look.Dim;
        remarkLabel.SetBounds(0, 43, 150, 20);
        remark.SetBounds(158, 40, 316, 24);
        remark.MaxLength = 80;
        remark.BorderStyle = BorderStyle.FixedSingle;
        remark.BackColor = Look.Card;
        remark.ForeColor = Look.Text;
        remark.TextChanged += delegate { remarkText = remark.Text.Trim(); };
        remark.Enter += delegate { AcceptButton = null; };         // Enter would disconnect
        remark.Leave += delegate { AcceptButton = connect; };
        bar.Controls.AddRange(new Control[] { logFps, saveFps, copyFps, clearFps, fpsNote, remarkLabel, remark });
        fpsGraph.Dock = DockStyle.Top;
        fpsGraph.Height = 172;
        fpsList.HeaderStyle = ColumnHeaderStyle.Nonclickable;      // stays in order of time
        p.Controls.Add(fpsList);
        p.Controls.Add(fpsGraph);
        p.Controls.Add(bar);
        Logging(false);

        logFps.Click += delegate { Logging(!logging); };
        clearFps.Click += delegate { fpsList.Items.Clear(); fpsGraph.Clear(); };
        copyFps.Click += delegate
        {
            try { Clipboard.SetText(FpsText("\t")); fpsNote.Text = L.T("Vágólapra másolva.", "Copied."); }
            catch (ExternalException) { fpsNote.Text = L.T("A vágólap foglalt, próbáld újra.", "The clipboard is busy, try again."); }
        };
        saveFps.Click += delegate
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = "CSV|*.csv";
                d.FileName = "fps_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".csv";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { File.WriteAllText(d.FileName, FpsText(";"), Encoding.UTF8); fpsNote.Text = L.T("Elmentve.", "Saved."); }
                catch (Exception e) { MessageBox.Show(this, L.T("Nem sikerült menteni: ", "Could not save: ") + e.Message, Text); }
            }
        };
        return p;
    }

    void Logging(bool on)
    {
        logging = on;
        logFps.Text = on ? L.T("FPS napló leállítása", "Stop FPS log") : L.T("FPS napló indítása", "Start FPS log");
        logFps.ForeColor = on ? Look.Red : Look.Green;
        fpsNote.Text = on ? L.T("Mérés...", "Measuring...") : L.T("20 másodpercenként ír egy sort.", "Writes a line every 20 seconds.");
    }

    string FpsText(string separator)
    {
        List<string> cells = new List<string>();
        foreach (ColumnHeader c in fpsList.Columns) cells.Add(c.Text);
        StringBuilder text = new StringBuilder(string.Join(separator, cells.ToArray()) + "\r\n");
        foreach (ListViewItem item in fpsList.Items)
        {
            cells.Clear();
            foreach (ListViewItem.ListViewSubItem c in item.SubItems)
                cells.Add(c.Text.Contains(separator) || c.Text.Contains("\"") ? "\"" + c.Text.Replace("\"", "\"\"") + "\"" : c.Text);
            text.Append(string.Join(separator, cells.ToArray()) + "\r\n");
        }
        return text.ToString();
    }

    // Called about once a second while the log is on, whatever page is open
    void LogFrames(Xbdm x, string name, string perfinfo)
    {
        List<string> frames = x.Send("frames");
        string note = remarkText;
        if (note != lastRemark) fpsLog.Clear();      // a line must not mix two settings
        lastRemark = note;
        if (frames == null)
        {
            Ui(delegate { Logging(false); fpsNote.Text = L.T("Ehhez az új xbdm.xex kell.", "This needs the new xbdm.xex."); });
            return;
        }
        if (perfinfo != null) fpsLog.AddLoad(perfinfo);
        bool full = fpsLog.Add(frames[0]);
        string[] load = full ? fpsLog.TakeLoad() : null;
        string now = fpsLog.Now == 0 ? L.T("nincs új képkocka", "no new frames") : fpsLog.Now.ToString("0") + " FPS";
        string[] line = !full ? null : new string[] { DateTime.Now.ToString("HH:mm:ss"), name,
            fpsLog.Average.ToString("0.0"), fpsLog.Low.ToString("0.0"), fpsLog.Max.ToString("0.0"), load[0], load[1], note };
        double fps = fpsLog.Now;
        Ui(delegate
        {
            if (!logging) return;
            fpsNote.Text = L.T("Mérés: ", "Measuring: ") + now;
            fpsGraph.Add(fps);
            if (line != null) fpsList.Items.Add(new ListViewItem(line)).EnsureVisible();
        });
    }

    Control ShotPage()
    {
        Panel p = new Panel(), bar = new Panel();
        bar.Dock = DockStyle.Top;
        bar.Height = 44;
        take.Location = new Point(0, 0);
        save.Location = new Point(138, 0);
        copy.Location = new Point(246, 0);
        redBlue.SetBounds(360, 6, 140, 22);
        redBlue.Text = L.T("Piros/kék csere", "Swap red/blue");
        shotNote.SetBounds(505, 8, 250, 20);
        shotNote.ForeColor = Look.Dim;
        save.Enabled = copy.Enabled = false;
        bar.Controls.AddRange(new Control[] { take, save, copy, redBlue, shotNote });
        picture.Dock = DockStyle.Fill;
        picture.SizeMode = PictureBoxSizeMode.Zoom;
        picture.BackColor = Look.Card;
        p.Controls.Add(picture);
        p.Controls.Add(bar);

        take.Click += delegate
        {
            take.Enabled = false;
            shotNote.Text = L.T("Készül...", "Working...");
            Do(delegate(Xbdm x)
            {
                List<string> perf = x.Send("perfinfo");
                Shot s = x.Screenshot();
                int shown = perf == null ? 0 : (int)Xbdm.Number(perf[0], "width");
                if (s != null && shown > s.Width - 32 && shown < s.Width) s.Shown = shown;
                Ui(delegate { shot = s; ShowShot(); });
            });
        };
        redBlue.CheckedChanged += delegate { if (shot != null) ShowShot(); };
        save.Click += delegate
        {
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Filter = L.T("PNG kép|*.png", "PNG picture|*.png");
                d.FileName = "xbox360_" + DateTime.Now.ToString("yyyyMMdd_HHmmss") + ".png";
                if (d.ShowDialog(this) != DialogResult.OK) return;
                try { picture.Image.Save(d.FileName, ImageFormat.Png); shotNote.Text = L.T("Elmentve.", "Saved."); }
                catch (Exception e) { MessageBox.Show(this, L.T("Nem sikerült menteni: ", "Could not save: ") + e.Message, Text); }
            }
        };
        copy.Click += delegate
        {
            try { Clipboard.SetImage(picture.Image); shotNote.Text = L.T("Vágólapra másolva.", "Copied."); }
            catch (ExternalException) { shotNote.Text = L.T("A vágólap foglalt, próbáld újra.", "The clipboard is busy, try again."); }
        };
        return p;
    }

    void ShowShot()
    {
        take.Enabled = data.Connected;
        if (shot == null) { shotNote.Text = L.T("A konzol nem adott képet.", "The console gave no picture."); return; }
        try
        {
            Image old = picture.Image;
            picture.Image = shot.ToBitmap(redBlue.Checked);
            if (old != null) old.Dispose();
            save.Enabled = copy.Enabled = true;
            shotNote.Text = picture.Image.Width + " × " + picture.Image.Height;
        }
        catch (IOException e) { shotNote.Text = L.T("Hiba: ", "Error: ") + e.Message; }
    }

    void Open(int index)
    {
        page = index;
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Visible = i == index;
            menu[i].BackColor = i == index ? Look.Card : Look.Side;
            menu[i].ForeColor = i == index ? Look.Green : Look.Text;
        }
        heading.Text = menu[index].Text.Trim();
        refresh.Visible = index == 2 || index == 3;
        program.Visible = index == 0;
        ReadPage();
    }

    // The lists are only read when they are on the screen
    void ReadPage()
    {
        if (!data.Connected || (page != 2 && page != 3)) return;
        refresh.Enabled = false;
        lastRead = Environment.TickCount;
        bool wantThreads = page == 2;
        Do(delegate(Xbdm x)
        {
            if (!Settled())
            {
                readLater = true;
                Ui(delegate { refresh.Enabled = true; });
                return;
            }
            List<ListViewItem> items = wantThreads ? ReadThreads(x) : ReadModules(x);
            Ui(delegate { (wantThreads ? threads : modules).Fill(items); refresh.Enabled = true; });
        });
    }

    void Home()
    {
        if (MessageBox.Show(this, L.T("A futó játék bezárul, a nem mentett állás elvész.\n\nMehet vissza a dashboardra?", "The running game closes and unsaved progress is lost.\n\nGo back to the dashboard?"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        Do(delegate(Xbdm x)
        {
            if (x.Send("dashboard") == null)
                Ui(delegate { MessageBox.Show(this, L.T("Ehhez az új xbdm.xex kell, a mostani nem ismeri a dashboard parancsot.",
                    "This needs the new xbdm.xex, the current one has no dashboard command."), Text); });
        });
    }

    // Threads and modules come and go while a program starts, the console is left alone meanwhile
    bool Settled() { return Environment.TickCount - changedAt > 5000; }

    void ColdRestart()
    {
        if (MessageBox.Show(this, L.T("A konzol teljesen újraindul, a játék nem mentett állása elvész.\n\nMehet a cold restart?", "The console restarts fully and unsaved progress is lost.\n\nCold restart now?"),
            Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
        Do(delegate(Xbdm x) { x.Send("magicboot cold"); throw new IOException(L.T("a konzol újraindul", "the console is restarting")); });
    }

    void Do(Action<Xbdm> job) { lock (jobs) jobs.Enqueue(job); }

    void Online(bool on)
    {
        data.Connected = on;
        home.Enabled = restart.Enabled = refresh.Enabled = take.Enabled = on;
        if (on) { ReadPage(); return; }
        data.Clear();
        program.Text = "";
        pages[page].Invalidate();
    }

    public void Start()
    {
        string host = address.Text.Trim();
        stop = false;
        connect.Text = L.T("Leválasztás", "Disconnect");
        worker = new Thread(delegate() { Work(host); });
        worker.IsBackground = true;
        worker.Start();
    }

    void Ui(MethodInvoker action)
    {
        try { BeginInvoke(action); }
        catch (InvalidOperationException) { }      // the window is already closed
    }

    void State(string s) { Ui(delegate { state.Text = s; }); }

    void Wait(int tenths)
    {
        for (int i = 0; i < tenths && !stop; i++)
        {
            lock (jobs) if (jobs.Count > 0) return;
            Thread.Sleep(100);
        }
    }

    // Stays connected until the user stops it, also across a restart of the console
    void Work(string host)
    {
        bool wasConnected = false;
        string end = L.T("Leválasztva", "Disconnected");
        while (!stop)
        {
            try
            {
                if (host == "")
                {
                    State(L.T("Konzol keresése...", "Searching for the console..."));
                    host = Xbdm.Find() ?? "";
                    if (host == "") throw new IOException(L.T("nem találtam konzolt, írd be az IP-címét", "no console found, type in its IP address"));
                }
                if (!wasConnected) State(L.T("Csatlakozás...", "Connecting..."));
                using (Xbdm x = new Xbdm(host))
                {
                    wasConnected = true;
                    string found = host;
                    Ui(delegate { address.Text = L.Address = found; L.Save(); });
                    lock (jobs) jobs.Clear();
                    List<string> name = x.Send("dbgname");
                    Ui(delegate { state.Text = L.T("Csatlakozva: ", "Connected: ") + (name == null ? found : name[0]); Online(true); });
                    Session(x);
                }
            }
            catch (Exception e)
            {
                if (!wasConnected)
                {
                    string other = stop || host == "" ? null : Xbdm.Find();      // the saved address may be old
                    if (other != null && other != host) { host = other; continue; }
                    end = L.T("Hiba: ", "Error: ") + e.Message;
                    break;
                }
                string why = e.Message;
                Ui(delegate { Online(false); state.Text = L.T("Újracsatlakozás...\n(", "Reconnecting...\n(") + why + ")"; });
                lock (jobs) jobs.Clear();
                Wait(30);
                if (!stop) host = Xbdm.Find() ?? host;       // it can get another address after a restart
            }
        }
        Ui(delegate { Online(false); state.Text = end; connect.Text = L.T("Csatlakozás", "Connect"); worker = null; });
    }

    void Session(Xbdm x)
    {
        string last = null;
        fpsLog.Clear();
        while (!stop)
        {
            List<string> perf = x.Send("perfinfo");
            List<string> info = x.Send("xbeinfo running");
            string title = (info == null ? null : Xbdm.Text(string.Join(" ", info.ToArray()), "name")) ?? "-";
            bool changed = last != null && title != last;
            if (title != last) { ranges = null; owners.Clear(); changedAt = Environment.TickCount; titleName = null; }
            last = title;
            titleFile = title.Substring(title.LastIndexOf('\\') + 1);
            Dictionary<string, int> load = !Settled() ? null : page == 2 ? ThreadLoad(x) : page == 3 ? ModuleLoad(x) : null;
            bool ofThreads = page == 2;
            if (titleName == null && Settled()) titleName = TitleName(x);
            string name = string.IsNullOrEmpty(titleName) ? ProgramName(title) : titleName;
            if (changed || !logging) fpsLog.Clear();
            if (logging) LogFrames(x, name, perf == null ? null : perf[0]);
            Ui(delegate
            {
                data.Title = title;
                program.Text = name;
                data.HasPerf = perf != null;
                if (perf != null) data.Set(perf[0]);
                bool complete = load == null || (ofThreads ? threads : modules).SetCpu(load);
                // another program has other threads and modules, and new ones can start any time
                if (changed || !complete && refresh.Enabled && Environment.TickCount - lastRead > 5000) ReadPage();
                pages[page].Invalidate();
            });
            if (readLater && Settled())
            {
                readLater = false;
                Ui(ReadPage);
            }
            Wait(10);
            for (;;)
            {
                Action<Xbdm> job;
                lock (jobs) { if (jobs.Count == 0) break; job = jobs.Dequeue(); }
                job(x);
            }
        }
        x.Send("bye");
    }

    static byte[] Memory(Xbdm x, long address, long length)
    {
        List<string> hex = x.Send("getmem addr=0x" + address.ToString("x") + " length=0x" + length.ToString("x"));
        if (hex == null) return null;
        string all = string.Concat(hex.ToArray());
        if (all.Length < length * 2) return null;
        byte[] b = new byte[length];
        for (int i = 0; i < length; i++)
            if (!byte.TryParse(all.Substring(i * 2, 2), NumberStyles.HexNumber, null, out b[i])) return null;   // "??"
        return b;
    }

    static long Big(byte[] b, int at, int size)
    {
        long v = 0;
        for (int i = 0; i < size; i++) v = v << 8 | b[at + i];
        return v;
    }

    // The name that the game itself carries, the same one as in the Guide. "" if it has none.
    static string TitleName(Xbdm x)
    {
        List<string> info = x.Send("titleinfo");
        if (info == null) return "";
        long data = Xbdm.Number(info[0], "data"), size = Xbdm.Number(info[0], "size");
        if (data <= 0 || size < 24) return "";
        byte[] h = Memory(x, data, 24);                      // XDBF: magic, version, table size, used, free size, used
        if (h == null || Big(h, 0, 4) != 0x58444246) return "";
        long table = Big(h, 8, 4), used = Big(h, 12, 4), start = 24 + table * 18 + Big(h, 16, 4) * 8;
        if (used < 1 || used > 4096 || used > table || start > size) return "";
        byte[] e = Memory(x, data + 24, used * 18);          // section, id, offset, size
        if (e == null) return "";
        int best = -1;
        for (int i = 0; i < used * 18; i += 18)
            if (Big(e, i, 2) == 3 && (best < 0 || Big(e, i + 2, 8) == 1)) best = i;      // texts, English if there is
        if (best < 0) return "";
        long at = start + Big(e, best + 10, 4), length = Big(e, best + 14, 4);
        if (length < 14 || length > 1 << 18 || at + length > size) return "";
        byte[] t = Memory(x, data + at, length);             // XSTR: magic, version, size, count, then id, length, UTF-8
        if (t == null || Big(t, 0, 4) != 0x58535452) return "";
        for (int i = 14; i + 4 <= length; i += 4 + (int)Big(t, i + 2, 2))
            if (Big(t, i, 2) == 0x8000 && i + 4 + Big(t, i + 2, 2) <= length)
                return Encoding.UTF8.GetString(t, i + 4, (int)Big(t, i + 2, 2)).Trim('\0', ' ');
        return "";
    }

    // "...\\games\\grand theft auto iv\\default.xex" -> "Grand Theft Auto IV", "...\\Aurora.xex" -> "Aurora"
    public static string ProgramName(string path)
    {
        string[] parts = path.Split('\\');
        string name = Path.GetFileNameWithoutExtension(parts[parts.Length - 1]);
        if (name.Equals("default", StringComparison.OrdinalIgnoreCase) && parts.Length > 1) name = parts[parts.Length - 2];
        if (name != name.ToLowerInvariant()) return name;
        name = CultureInfo.InvariantCulture.TextInfo.ToTitleCase(name);
        return Regex.Replace(name, @"\b(Ii|Iii|Iv|Vi|Vii|Viii|Ix)\b", delegate(Match m) { return m.Value.ToUpperInvariant(); });
    }

    // Percent of one hardware thread by thread id, NULL if this XBDM can't tell
    static Dictionary<string, int> ThreadLoad(Xbdm x)
    {
        List<string> lines = x.Send("perfthreads");
        if (lines == null || lines.Count == 0) return null;
        Dictionary<string, int> load = new Dictionary<string, int>();
        int samples = 0;
        foreach (string s in lines)
        {
            string[] p = s.Split(' ');
            int hits;
            if (p.Length != 2 || !int.TryParse(p[1], out hits)) continue;
            if (p[0] == "0") samples = hits;                 // the first line
            else if (samples > 0) load[p[0].ToUpperInvariant().PadLeft(8, '0')] = hits * 100 / samples;
        }
        return samples > 0 ? load : null;
    }

    // The threads of a module are the ones that start in it. What a plugin does in a hook, on the
    // game's thread, counts as the game's.
    Dictionary<string, int> ModuleLoad(Xbdm x)
    {
        Dictionary<string, int> load = new Dictionary<string, int>(), byThread = ThreadLoad(x);
        if (byThread == null) return null;
        foreach (KeyValuePair<string, int> t in byThread)
        {
            string owner;
            if (!owners.TryGetValue(t.Key, out owner))
            {
                List<string> info = x.Send("threadinfo thread=0x" + t.Key);
                if (info == null || info.Count == 0) continue;
                owner = ModuleOf(x, t.Key, info[0]);
            }
            int sum;
            load.TryGetValue(owner, out sum);
            if (owner != "") load[owner] = sum + t.Value;
        }
        return load;
    }

    string ModuleOf(Xbdm x, string thread, string info)
    {
        long start = Xbdm.Number(info, "start");
        string owner = "";
        foreach (Module m in Ranges(x))
            if (start >= m.Base && start < m.Base + m.Size) owner = m.Name;
        // xam starts the main thread of every title. Ids with F9 belong to the title, FB to the system.
        if (thread.StartsWith("F9") && owner.Equals("xam.xex", StringComparison.OrdinalIgnoreCase))
            foreach (Module m in ranges)
                if (m.Name.Equals(titleFile, StringComparison.OrdinalIgnoreCase)) owner = m.Name;
        return owners[thread] = owner;
    }

    List<Module> Ranges(Xbdm x)
    {
        if (ranges != null) return ranges;
        ranges = new List<Module>();
        foreach (string s in x.Send("modules") ?? new List<string>())
        {
            Module m;
            m.Name = Xbdm.Text(s, "name") ?? "";
            m.Base = Xbdm.Number(s, "base");
            m.Size = Xbdm.Number(s, "size");
            ranges.Add(m);
        }
        return ranges;
    }

    static string ThreadName(Xbdm x, string info)
    {
        long at = Xbdm.Number(info, "nameaddr"), length = Xbdm.Number(info, "namelen");
        if (at <= 0 || length <= 0) return "";
        List<string> hex = x.Send("getmem addr=0x" + at.ToString("x") + " length=0x" + Math.Min(length, 64).ToString("x"));
        if (hex == null) return "";
        string all = string.Concat(hex.ToArray());
        StringBuilder name = new StringBuilder();
        int c;
        for (int i = 0; i + 1 < all.Length; i += 2)
        {
            if (!int.TryParse(all.Substring(i, 2), NumberStyles.HexNumber, null, out c) || c < 32 || c > 126) break;
            name.Append((char)c);
        }
        return name.ToString();
    }

    List<ListViewItem> ReadThreads(Xbdm x)
    {
        List<ListViewItem> items = new List<ListViewItem>();
        ranges = null;
        List<string> ids = x.Send("threads") ?? new List<string>();
        Dictionary<string, int> running = ThreadLoad(x);     // has XBDM's own thread too, the list leaves it out
        foreach (string key in running == null ? new string[0] : new List<string>(running.Keys).ToArray())
        {
            string id = ((int)uint.Parse(key, NumberStyles.HexNumber)).ToString();
            if (!ids.Contains(id)) ids.Add(id);
        }
        foreach (string id in ids)
        {
            uint n;
            if (stop) break;
            if (!uint.TryParse(id.TrimStart('-'), out n)) continue;
            if (id.StartsWith("-")) n = (uint)-(int)n;       // the console prints it as signed
            List<string> info = x.Send("threadinfo thread=0x" + n.ToString("x"));
            if (info == null || info.Count == 0) continue;   // it ended in the meantime
            string s = info[0];
            string key = n.ToString("X8");
            items.Add(DarkList.Item(key, key, "-", ThreadName(x, s), ModuleOf(x, key, s), Xbdm.Number(s, "proc").ToString(),
                Xbdm.Text(s, "priority"), Xbdm.Text(s, "suspend") == "0" ? "" : L.T("igen", "yes"), Xbdm.Text(s, "start")));
        }
        return items;
    }

    List<ListViewItem> ReadModules(Xbdm x)
    {
        List<ListViewItem> items = new List<ListViewItem>();
        ranges = null;
        owners.Clear();
        foreach (Module m in Ranges(x))
            items.Add(DarkList.Item(m.Name, m.Name, "-", "0x" + m.Base.ToString("x8"), (m.Size / 1024).ToString()));
        return items;
    }

    [STAThread]
    static void Main(string[] args)
    {
        Application.EnableVisualStyles();
        L.Load();
        if (args.Length > 0) L.Address = args[0];            // OpenXBDM-Monitor.exe 192.168.0.10
        Data data = new Data();
        MainForm old = null;
        do                                                   // changing the language opens a new window
        {
            MainForm form = new MainForm(data);
            if (old != null)
            {
                form.StartPosition = FormStartPosition.Manual;
                form.Bounds = old.WindowState == FormWindowState.Normal ? old.Bounds : old.RestoreBounds;
                form.WindowState = old.WindowState;
                form.Open(old.page);
            }
            if (args.Length > 0 || old != null && old.worker != null) form.Shown += delegate { form.Start(); };
            Application.Run(form);
            old = form;
        } while (old.Reopen);
    }
}
