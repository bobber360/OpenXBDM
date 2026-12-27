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

[assembly: System.Reflection.AssemblyInformationalVersion("1.1")]

// One connection to XBDM: text commands over TCP port 730
class Xbdm : IDisposable
{
    readonly TcpClient tcp = new TcpClient();
    readonly Stream stream, reader;
    public readonly string Host;

    public Xbdm(string host)
    {
        Host = host;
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

    byte[] Bytes(int size)
    {
        byte[] b = new byte[size];
        for (int at = 0; at < size; )
        {
            int n = reader.Read(b, at, size - at);
            if (n <= 0) throw new IOException(L.T("megszakadt a kapcsolat", "the connection was lost"));
            at += n;
        }
        return b;
    }

    // NULL if the console can't read it
    public byte[] ReadFile(string path)
    {
        byte[] b = Encoding.ASCII.GetBytes("getfile name=\"" + path + "\"\r\n");
        stream.Write(b, 0, b.Length);
        if (!Line().StartsWith("203")) return null;
        int size = BitConverter.ToInt32(Bytes(4), 0);
        if (size < 0 || size > 1 << 20) throw new IOException(L.T("túl nagy fájl", "the file is too large"));
        return Bytes(size);
    }

    public bool WriteFile(string path, byte[] content)
    {
        byte[] b = Encoding.ASCII.GetBytes("sendfile name=\"" + path + "\" length=0x" + content.Length.ToString("x") + "\r\n");
        stream.Write(b, 0, b.Length);
        if (!Line().StartsWith("204")) return false;
        stream.Write(content, 0, content.Length);
        return Line().StartsWith("200");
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

// Language and settings, kept in %APPDATA%\OpenXBDM-Monitor.txt: language, address, phone page on, its PIN, lines of the graph
static class L
{
    public static bool Hungarian = CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "hu";
    public static string Address = "", Pin = "";
    public static bool Phone;
    public static int Lines = 3;                     // of the graph: 1 CPU, 2 GPU, 4 memory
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
            if (s.Length < 4) return;
            Phone = s[2] == "phone";
            Pin = s[3];
            if (s.Length > 4) int.TryParse(s[4], out Lines);
        }
        catch (IOException) { }                    // first start
        catch (UnauthorizedAccessException) { }
    }

    public static void Save()
    {
        try { File.WriteAllLines(file, new string[] { Hungarian ? "hu" : "en", Address, Phone ? "phone" : "", Pin, Lines.ToString() }); }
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

// A check box that looks like the switches of the phone page
class Switch : CheckBox
{
    public Switch() { SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true); }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.Clear(Look.Back);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        float y = (Height - 18) / 2f;
        Look.Round(g, Checked ? Color.FromArgb(92, 154, 46) : Look.Track, new RectangleF(1, y, 34, 18), 9);
        using (Brush b = new SolidBrush(Color.White)) g.FillEllipse(b, Checked ? 19 : 3, y + 2, 14, 14);
        TextRenderer.DrawText(g, Text, Font, new Rectangle(42, 0, Width - 42, Height), Look.Text, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
        if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle, Look.Text, Look.Back);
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
    public readonly List<int> CpuHistory = new List<int>(), GpuHistory = new List<int>(), MemoryHistory = new List<int>();

    public int Memory { get { return TotalKb > 0 && FreeKb >= 0 ? (int)((TotalKb - FreeKb) * 100 / TotalKb) : -1; } }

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
        MemoryHistory.Add(Math.Max(Memory, 0));
        if (CpuHistory.Count > Points) { CpuHistory.RemoveAt(0); GpuHistory.RemoveAt(0); MemoryHistory.RemoveAt(0); }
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

// A patch file of XPatch360 on the console, named "545407F2 (TU8) Grand Theft Auto IV.toml"
class PatchFile
{
    public string File, Id, Game = "", Tu = "TU0", Tags = "";        // without a TU in its name it is for the base game
    public string Regions = "", GameRegions = "";    // of the discs: beside the game if all its files have the same ones
    public bool Installed, Twin;                     // Twin: another file has the same label

    public PatchFile(string file)
    {
        File = file;
        Id = file.Substring(0, 8).ToUpperInvariant();
        string rest = Regex.Replace(file.Substring(8, file.Length - 13), @"\.patch$", "");
        foreach (Match m in Regex.Matches(rest, @"\(([^)]*)\)"))
            if (Regex.IsMatch(m.Groups[1].Value, @"^(?i)tu\d{1,4}$")) Tu = m.Groups[1].Value.ToUpperInvariant();
            else Tags += ", " + m.Groups[1].Value;
        Game = CleanName(Regex.Replace(rest, @"\([^)]*\)?", "").Trim(' ', '-'));
    }

    // Some names end with the update too, which is shown beside the name
    public static string CleanName(string s) { return Regex.Replace(s, @"(?i)[ ,-]*\(?\bTU ?\d+\)?\s*$", "").Trim(); }

    static string Bracket(string regions) { return regions == "" ? "" : " [" + regions + "]"; }

    public string Title { get { return Game + Bracket(GameRegions); } }

    public string Label
    {
        get { return Tu + (Update == 0 ? L.T(" (alapjáték)", " (base game)") : "") + Tags + (GameRegions == "" ? Bracket(Regions) : "") + (Twin ? " - " + File : ""); }
    }

    int Update { get { return int.Parse(Tu.Substring(2)); } }

    public static int Compare(PatchFile a, PatchFile b)
    {
        int c = string.Compare(a.Game, b.Game, StringComparison.CurrentCultureIgnoreCase);
        if (c == 0) c = string.CompareOrdinal(a.Id, b.Id);
        if (c == 0) c = a.Update.CompareTo(b.Update);
        return c != 0 ? c : string.CompareOrdinal(a.File, b.File);
    }
}

class Patch
{
    public string Name = "", Desc = "", Author = "", Clash = "";     // Clash: enabled patches that write the same place
    public int Index;                                // in the file
    public bool On, CanSwitch;
    public readonly List<string> At = new List<string>();
}

// What XPatch360 keeps on the console in Hdd:\Patches. Only is_enabled lines of patch files and values
// of its settings file are ever changed, the same as its menu in Aurora does.
static class Patches
{
    const string Folder = "Hdd:\\Patches\\", Own = Folder + "XPatch360\\";
    static readonly Encoding Latin = Encoding.GetEncoding(28591);    // keeps every byte as it is
    static List<PatchFile> list;                     // of this connection, there can be hundreds of files
    static int source;                               // of the installed games: 0 Aurora's library, 3 the same but saved earlier, 1 its cover folders, 2 XPatch360's cache
    static readonly Dictionary<string, string[]> headers = new Dictionary<string, string[]>();   // file -> the game's full name, regions
    public static string Aurora = "Hdd:\\Aurora\\";   // replaced by the real folder when Aurora runs

    public static void Forget() { list = null; }

    // Is XPatch360 on this console? It makes its settings file when it first starts.
    public static bool Installed(Xbdm x)
    {
        List<string> dir = Names(x, Own);
        return dir != null && dir.Exists(delegate(string s) { return s.Equals("XPatch360.ini", StringComparison.OrdinalIgnoreCase); });
    }

    static readonly string[] regionNames = { "Europe", "EU", "Japan", "JP", "Australia", "AU", "Spain", "ES", "Germany", "DE", "France", "FR", "Italy", "IT", "Korea", "KR", "Netherlands", "NL" };

    // The full name of the game, and the regions of its discs from the comments of the media IDs, like
    //   #media_id = "24367742" # Disc (USA, Europe): https://...
    static string[] Header(Xbdm x, string file)
    {
        string[] h;
        if (headers.TryGetValue(file, out h)) return h;
        byte[] b = Read(x, file);
        if (b == null) return new string[] { "", "" };
        string text = Encoding.UTF8.GetString(b);
        int end = text.IndexOf("[[patch]]", StringComparison.Ordinal);
        if (end >= 0) text = text.Substring(0, end);
        List<string> regions = new List<string>();
        foreach (Match m in Regex.Matches(text, "(?m)^(?!\\s*title_id)[^\r\n]*?\"[0-9A-Fa-f]{8}\"[ \t]*,?[ \t]*#[^(\r\n]*\\(([^)\r\n]*)\\)"))
            foreach (string part in m.Groups[1].Value.Split(','))
            {
                string region = part.Trim();
                int known = Array.IndexOf(regionNames, region);
                if (known >= 0 && known % 2 == 0) region = regionNames[known + 1];
                if (region != "" && !regions.Contains(region)) regions.Add(region);
            }
        Match name = Regex.Match(text, "(?m)^\\s*title_name\\s*=\\s*\"([^\"\r\n]+)\"");
        return headers[file] = new string[] { PatchFile.CleanName(name.Groups[1].Value), string.Join(", ", regions.ToArray()) };
    }

    // Only names of patch files: what comes from the phone can't reach any other file
    static bool Valid(string name) { return Regex.IsMatch(name, "^[0-9A-Fa-f]{8}[^\\\\/:\"\\x00-\\x1F\\x7F-\\uFFFF]{0,60}\\.toml\\z"); }

    // The names in a folder, NULL if there is no such folder
    static List<string> Names(Xbdm x, string path)
    {
        List<string> dir = x.Send("dirlist name=\"" + path + "\"") ?? x.Send("dirlist name=\"" + path.TrimEnd('\\') + "\"");
        return dir == null ? null : dir.ConvertAll(delegate(string s) { return Xbdm.Text(s, "name") ?? ""; });
    }

    // The title IDs that lines start with
    static List<string> Ids(IEnumerable<string> lines)
    {
        List<string> ids = new List<string>();
        foreach (string s in lines)
            if (Regex.IsMatch(s, "^[0-9A-Fa-f]{8}[_ ]")) ids.Add(s.Substring(0, 8).ToUpperInvariant());
        return ids;
    }

    // All patch files in order of the game's name. Id is the title that runs now.
    public static List<PatchFile> List(Xbdm x, bool fresh, out string id, out int from)
    {
        List<string> title = x.Send("titleinfo");
        id = (title == null ? 0 : Math.Max(Xbdm.Number(title[0], "titleid"), 0)).ToString("X8");
        if (list == null || fresh || source == 1 || source == 2)     // without Aurora's library, look for it again
        {
            List<string> dir = Names(x, Folder);
            if (dir == null) throw new PatchError(L.T("Nincs Hdd:\\Patches mappa a konzolon. Fent van az XPatch360?", "There is no Hdd:\\Patches folder on the console. Is XPatch360 installed?"));
            List<PatchFile> files = dir.FindAll(Valid).ConvertAll(delegate(string f) { return new PatchFile(f); });
            bool old;
            List<string> games = Library.Read(x.Host, Aurora, out old);
            source = games == null ? 1 : old ? 3 : 0;
            if (games == null)                       // its folders <title ID>_<number>, deleted games can still have one
            {
                List<string> covers = Names(x, Aurora + "Data\\GameData\\");
                if (covers != null) games = Ids(covers);
            }
            if (games == null)                       // the games that XPatch360 has seen running
            {
                source = 2;
                byte[] cache = x.ReadFile(Own + "XPatch360.cache");
                games = Ids(cache == null ? new string[0] : Latin.GetString(cache).Split('\n'));
            }
            if (fresh) headers.Clear();
            Dictionary<string, List<PatchFile>> byId = new Dictionary<string, List<PatchFile>>();
            foreach (PatchFile f in files)
            {
                if (!byId.ContainsKey(f.Id)) byId[f.Id] = new List<PatchFile>();
                byId[f.Id].Add(f);
                f.Installed = games.Contains(f.Id);
            }
            foreach (List<PatchFile> game in byId.Values)
            {
                string name = "", full = "";         // file names are cut to 42 characters, the full name is in the file
                foreach (PatchFile f in game)
                {
                    if (f.Game != "" && (name == "" || f.Game.Length < name.Length)) name = f.Game;
                    if (!f.Installed) continue;      // there can be hundreds, so only these are read
                    string[] h = Header(x, f.File);
                    if (full == "") full = h[0];
                    f.Regions = h[1];
                }
                bool same = game.TrueForAll(delegate(PatchFile f) { return f.Regions == game[0].Regions; });
                foreach (PatchFile f in game)
                {
                    f.Game = full != "" ? full : name != "" ? name : f.Id;
                    if (same) f.GameRegions = f.Regions;
                }
                List<string> labels = game.ConvertAll(delegate(PatchFile f) { return f.Label; });
                for (int i = 0; i < game.Count; i++) game[i].Twin = labels.IndexOf(labels[i]) != labels.LastIndexOf(labels[i]);
            }
            files.Sort(PatchFile.Compare);
            list = files;
        }
        from = source;
        return list;
    }

    public static byte[] ListJson(Xbdm x, bool fresh)
    {
        string id;
        int from;
        List<string> files = List(x, fresh, out id, out from).ConvertAll(delegate(PatchFile f)
        {
            return "[" + Phone.Quote(f.Id) + "," + Phone.Quote(f.Title) + "," + Phone.Quote(f.File) + "," + Phone.Quote(f.Label) + "," + (f.Installed ? "true" : "false") + "]";
        });
        return Encoding.UTF8.GetBytes("{\"files\":[" + string.Join(",", files.ToArray()) + "],\"source\":" + from + ",\"running\":\"" + id + "\"}");
    }

    static byte[] Read(Xbdm x, string name)
    {
        byte[] b = Valid(name) ? x.ReadFile(Folder + name) : null;
        // XBDM sends zeros for what it could not read
        return b == null || Array.IndexOf(b, (byte)0) >= 0 ? null : b;
    }

    // The patches of a file, the ones made for the console first
    public static List<Patch> Open(Xbdm x, string name)
    {
        byte[] b = Read(x, name);
        if (b == null) throw new PatchError(L.T("Nem sikerült elolvasni a fájlt.", "Could not read the file."));
        return Parse(Encoding.UTF8.GetString(b));
    }

    static string Unquote(string v)
    {
        Match m = Regex.Match(v, "^\"((?:[^\"\\\\]|\\\\.)*)\"|^'([^']*)'");
        if (!m.Success) return v;
        return !m.Groups[1].Success ? m.Groups[2].Value : Regex.Replace(m.Groups[1].Value, @"\\(.)", delegate(Match c)
        {
            return c.Groups[1].Value == "n" ? "\n" : c.Groups[1].Value == "t" ? " " : c.Groups[1].Value;
        });
    }

    public static List<Patch> Parse(string toml)
    {
        List<Patch> patches = new List<Patch>(), console = new List<Patch>();
        Patch p = null;
        bool inside = false;                         // in the patch itself, not in its [[patch.be32]] parts
        foreach (string line in toml.Split('\n'))
        {
            string t = line.Trim();
            Match m = Regex.Match(t, @"^(\w+)\s*=\s*(.*)$");
            if (t.StartsWith("[[patch]]", StringComparison.Ordinal))
            {
                p = new Patch();
                p.Index = patches.Count;
                p.Name = "Patch " + (p.Index + 1);
                patches.Add(p);
                inside = true;
            }
            else if (t.StartsWith("[", StringComparison.Ordinal)) inside = false;
            else if (p == null || !m.Success) continue;
            else if (!inside) { if (m.Groups[1].Value == "address") p.At.Add(Regex.Match(m.Groups[2].Value, @"^\w*").Value.ToLowerInvariant()); }
            else if (m.Groups[1].Value == "name") p.Name = Unquote(m.Groups[2].Value);
            else if (m.Groups[1].Value == "desc") p.Desc = Unquote(m.Groups[2].Value);
            else if (m.Groups[1].Value == "author") p.Author = Unquote(m.Groups[2].Value);
            else if (m.Groups[1].Value == "is_enabled")
            {
                p.CanSwitch = Regex.IsMatch(m.Groups[2].Value, @"^(true|false)\b");
                p.On = m.Groups[2].Value.StartsWith("true", StringComparison.Ordinal);
            }
        }
        foreach (Patch a in patches)
            foreach (Patch b in patches)
                if (a != b && a.On && b.On && a.At.Exists(b.At.Contains)) a.Clash += (a.Clash == "" ? "" : ", ") + b.Name;
        console = patches.FindAll(ForConsole);
        console.AddRange(patches.FindAll(delegate(Patch q) { return !ForConsole(q); }));
        return console;
    }

    static bool ForConsole(Patch p) { return p.Name.IndexOf("(console", StringComparison.OrdinalIgnoreCase) >= 0; }

    public static byte[] Json(List<Patch> patches)
    {
        return Encoding.UTF8.GetBytes("[" + string.Join(",", patches.ConvertAll(delegate(Patch p)
        {
            return "{\"index\":" + p.Index + ",\"on\":" + (p.On ? "true" : "false") + ",\"fixed\":" + (p.CanSwitch ? "false" : "true") + ",\"name\":" + Phone.Quote(p.Name) +
                ",\"desc\":" + Phone.Quote(p.Desc) + ",\"author\":" + Phone.Quote(p.Author) + ",\"clash\":" + Phone.Quote(p.Clash) + "}";
        }).ToArray()) + "]");
    }

    // Turns the patch with this number on or off, and returns the patches of the changed file
    public static List<Patch> Set(Xbdm x, string name, int index, bool on)
    {
        byte[] old = Read(x, name);
        string text = old == null ? null : Change(Latin.GetString(old), index, on);
        if (text == null) throw new PatchError(L.T("Nem sikerült, a fájl nem változott.", "It didn't work, the file was not changed."));
        byte[] now = Latin.GetBytes(text);
        Write(x, Folder + name, old, now);
        return Parse(Encoding.UTF8.GetString(now));
    }

    public static readonly string Backup = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenXBDM-Monitor-backup");

    // Keeps the old content on the PC, reads the file back, and restores it if it isn't what was written.
    // Old is NULL for a new file.
    static void Write(Xbdm x, string path, byte[] old, byte[] now)
    {
        string copy = Path.Combine(Backup, path.Substring(path.LastIndexOf('\\') + 1)), problem = L.T("nem sikerült írni", "could not write");
        try
        {
            Directory.CreateDirectory(Backup);
            if (old != null) File.WriteAllBytes(copy, old);
        }
        catch (Exception e) { throw new PatchError(L.T("Nem tudtam menteni az eredetit a PC-re, ezért nem írtam semmit: ", "Could not keep a copy on the PC, so nothing was written: ") + e.Message); }
        try
        {
            if (x.WriteFile(path, now))
            {
                byte[] check = x.ReadFile(path);
                if (check != null && Latin.GetString(check) == Latin.GetString(now)) return;
                problem = L.T("a konzolon más van, mint amit írtam", "the console has something else than what was written");
            }
            if (old != null) x.WriteFile(path, old);
        }
        catch (IOException e)
        {
            problem = e.Message;
            x.Dispose();                             // a late answer would be taken for the next one's, so connect again
        }
        throw new PatchError(L.T("Hiba a fájl írásakor (", "Error while writing the file (") + problem + ")." +
            (old == null ? "" : L.T(" Az eredeti a PC-n itt van: ", " The original is on the PC: ") + copy));
    }

    static string Change(string toml, int index, bool on)
    {
        string[] lines = toml.Split('\n');
        int patch = -1;
        bool inside = false;
        for (int i = 0; i < lines.Length; i++)
        {
            string t = lines[i].Trim();
            if (t.StartsWith("[[patch]]", StringComparison.Ordinal)) { patch++; inside = true; }
            else if (t.StartsWith("[", StringComparison.Ordinal)) inside = false;
            else if (inside && patch == index && Regex.IsMatch(lines[i], @"^\s*is_enabled\s*=\s*(true|false)\b"))
            {
                lines[i] = Regex.Replace(lines[i], @"^(\s*is_enabled\s*=\s*)(true|false)", "$1" + (on ? "true" : "false"));
                return string.Join("\n", lines);
            }
        }
        return null;
    }

    // --- the settings of XPatch360, in XPatch360.ini

    public static readonly string[] Switches = { "notify", "log", "early_patch", "debug" };
    public static readonly int[] LogSizes = { 32, 64, 128, 256, 512 };       // the same as in Aurora

    // The content of a file in XPatch360's own folder, NULL if there is no such file yet
    static byte[] ReadOwn(Xbdm x, string name)
    {
        List<string> dir = Names(x, Own);
        if (dir == null) throw new PatchError(L.T("Nem találom az XPatch360 mappáját (Hdd:\\Patches\\XPatch360).", "Could not find the folder of XPatch360 (Hdd:\\Patches\\XPatch360)."));
        if (!dir.Exists(delegate(string s) { return s.Equals(name, StringComparison.OrdinalIgnoreCase); })) return null;
        byte[] b = x.ReadFile(Own + name);
        if (b == null || Array.IndexOf(b, (byte)0) >= 0) throw new PatchError(L.T("Nem sikerült elolvasni: ", "Could not read ") + name);
        return b;
    }

    // key -> value as the plugin understands it: 0 or 1, and the size for log_max_kb
    static Dictionary<string, int> Values(string ini)
    {
        Dictionary<string, int> v = new Dictionary<string, int>();
        v["notify"] = v["log"] = 1;                  // the plugin's own defaults
        v["early_patch"] = v["debug"] = 0;
        v["log_max_kb"] = 64;
        foreach (string line in ini.Split('\n'))
        {
            Match m = Regex.Match(line, @"^\s*(\w+)\s*=\s*([^;\s]*)");
            string key = m.Groups[1].Value.ToLowerInvariant(), value = m.Groups[2].Value;
            int n;
            if (!m.Success || !v.ContainsKey(key)) continue;
            if (key != "log_max_kb") v[key] = Regex.IsMatch(value, "^(1|t|on)", RegexOptions.IgnoreCase) ? 1 : 0;
            else if (int.TryParse(value, out n)) v[key] = Math.Max(8, Math.Min(n, 4096));
        }
        return v;
    }

    static byte[] ReadIni(Xbdm x)
    {
        byte[] b = ReadOwn(x, "XPatch360.ini");
        if (b == null || b.Length == 0) throw new PatchError(L.T("Nincs meg az XPatch360.ini a konzolon. Az XPatch360 készíti el, amikor elindul.", "XPatch360.ini is not on the console. XPatch360 makes it when it starts."));
        return b;
    }

    public static Dictionary<string, int> Settings(Xbdm x)
    {
        return Values(Latin.GetString(ReadIni(x)));
    }

    public static Dictionary<string, int> SetSetting(Xbdm x, string key, int value)
    {
        if (key == "log_max_kb" ? Array.IndexOf(LogSizes, value) < 0 : Array.IndexOf(Switches, key) < 0 || value != 0 && value != 1)
            throw new PatchError(L.T("Ismeretlen beállítás.", "Unknown setting."));
        byte[] old = ReadIni(x);
        string ini = ChangeIni(Latin.GetString(old), key, value.ToString());
        Write(x, Own + "XPatch360.ini", old, Latin.GetBytes(ini));
        return Values(ini);
    }

    // Changes one value, the comment after it stays in its column
    static string ChangeIni(string ini, string key, string value)
    {
        bool found = false;
        ini = Regex.Replace(ini, @"(?im)^([ \t]*" + key + @"[ \t]*=[ \t]*)([^;\s]*)([ \t]*)", delegate(Match m)
        {
            found = true;
            int width = m.Groups[2].Length + m.Groups[3].Length;
            return m.Groups[1].Value + value + (m.Groups[3].Length == 0 ? "" : new string(' ', Math.Max(width - value.Length, 1)));
        });
        return found ? ini : ini + (ini.EndsWith("\n", StringComparison.Ordinal) ? "" : "\r\n") + key + " = " + value + "\r\n";
    }

    // Debug mode: the plugin dumps the code of the next game, then removes this line
    public static void DumpNext(Xbdm x)
    {
        byte[] old = ReadOwn(x, "XPatch360.dump");
        string text = old == null ? "" : Latin.GetString(old);
        if (Regex.IsMatch(text, @"(?im)^\s*next code\s*$")) return;
        Write(x, Own + "XPatch360.dump", old, Latin.GetBytes(text + (text == "" || text.EndsWith("\n", StringComparison.Ordinal) ? "" : "\r\n") + "next code\r\n"));
    }

    public static byte[] Json(Dictionary<string, int> settings)
    {
        List<string> pairs = new List<string>();
        foreach (KeyValuePair<string, int> s in settings) pairs.Add("\"" + s.Key + "\":" + s.Value);
        return Encoding.UTF8.GetBytes("{" + string.Join(",", pairs.ToArray()) + "}");
    }
}

// The games in Aurora's library. XBDM can't read its database while Aurora has it open, but Aurora's own
// FTP server can. The last list is kept on the PC for the time when a game runs instead of Aurora.
static class Library
{
    static readonly string saved = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "OpenXBDM-Monitor-games.txt");

    // Title IDs, NULL if they can't be had. Folder is Aurora's, like \Device\Harddisk0\Partition1\Aurora\
    public static List<string> Read(string host, string folder, out bool old)
    {
        old = false;
        string temp = null;
        try
        {
            byte[] db = Download(host, folder);
            if (db != null)
            {
                temp = Path.GetTempFileName();
                File.WriteAllBytes(temp, db);
                List<string> ids = Query(temp);
                if (ids != null) { File.WriteAllLines(saved, ids.ToArray()); return ids; }
            }
        }
        catch (IOException) { }                      // no FTP: a game runs, or it is off in Aurora
        catch (SocketException) { }
        catch (UnauthorizedAccessException) { }
        catch (DllNotFoundException) { }             // before Windows 10
        finally { if (temp != null) try { File.Delete(temp); } catch (IOException) { } }
        old = true;
        try { return File.Exists(saved) ? new List<string>(File.ReadAllLines(saved)) : null; }
        catch (IOException) { return null; }
    }

    static TcpClient Connect(string host, int port)
    {
        TcpClient c = new TcpClient();
        IAsyncResult r = c.BeginConnect(host, port, null, null);
        if (!r.AsyncWaitHandle.WaitOne(2000)) { c.Close(); throw new IOException("FTP"); }
        c.EndConnect(r);
        c.ReceiveTimeout = c.SendTimeout = 5000;
        return c;
    }

    static string Ask(StreamReader reader, Stream stream, string command)
    {
        if (command != null)
        {
            byte[] b = Encoding.ASCII.GetBytes(command + "\r\n");
            stream.Write(b, 0, b.Length);
        }
        string s;
        do { s = reader.ReadLine(); if (s == null) throw new IOException("FTP"); }
        while (!Regex.IsMatch(s, "^[0-9]{3}( |$)"));  // "230-..." goes on in the next line
        return s;
    }

    static byte[] Download(string host, string folder)
    {
        string path = Regex.Replace(folder, @"^(\\Device\\Harddisk0\\Partition1|Hdd:)\\", @"Hdd1\", RegexOptions.IgnoreCase);
        path = Regex.Replace(path, @"^\\Device\\Mass(\d)\\", @"Usb$1\", RegexOptions.IgnoreCase);
        if (path.StartsWith("\\")) return null;       // a drive that FTP doesn't have
        foreach (string user in new string[] { "xboxftp", "xbox" })      // the usual ones of Aurora and FSD, also as the password
            using (TcpClient c = Connect(host, 21))
            {
                Stream stream = c.GetStream();
                StreamReader reader = new StreamReader(stream, Encoding.ASCII);
                Ask(reader, stream, null);
                string login = Ask(reader, stream, "USER " + user);
                if (login[0] == '3') login = Ask(reader, stream, "PASS " + user);
                if (login[0] != '2') continue;
                Ask(reader, stream, "TYPE I");
                Ask(reader, stream, "CWD /");
                foreach (string part in (path + "Data\\Databases").Split('\\'))
                    if (Ask(reader, stream, "CWD " + part)[0] != '2') return null;
                Match m = Regex.Match(Ask(reader, stream, "PASV"), @"\d+,\d+,\d+,\d+,(\d+),(\d+)");
                if (!m.Success) return null;
                using (TcpClient d = Connect(host, int.Parse(m.Groups[1].Value) * 256 + int.Parse(m.Groups[2].Value)))
                {
                    if (Ask(reader, stream, "RETR content.db")[0] != '1') return null;
                    MemoryStream all = new MemoryStream();
                    d.GetStream().CopyTo(all);
                    return Ask(reader, stream, null)[0] == '2' ? all.ToArray() : null;
                }
            }
        return null;
    }

    // Windows has SQLite built in
    [DllImport("winsqlite3.dll")] static extern int sqlite3_open(byte[] file, out IntPtr db);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int length, out IntPtr query, IntPtr rest);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_step(IntPtr query);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_column_int(IntPtr query, int column);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_finalize(IntPtr query);
    [DllImport("winsqlite3.dll")] static extern int sqlite3_close(IntPtr db);

    static List<string> Query(string file)
    {
        List<string> ids = new List<string>();
        IntPtr db, query = IntPtr.Zero;
        int state = sqlite3_open(Encoding.UTF8.GetBytes(file + "\0"), out db);
        if (state == 0) state = sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes("SELECT DISTINCT TitleId FROM ContentItems\0"), -1, out query, IntPtr.Zero);
        if (state == 0) while ((state = sqlite3_step(query)) == 100) ids.Add(sqlite3_column_int(query, 0).ToString("X8"));
        sqlite3_finalize(query);
        sqlite3_close(db);
        return state == 101 ? ids : null;            // 101: read to the end
    }
}

class PatchError : Exception { public PatchError(string s) : base(s) { } }

// The page for the phone. The console is only asked by the monitor's own connection, this hands on
// what the monitor already knows. Every request but the page and its icon needs the PIN, in a header
// that other websites can't send.
class Phone
{
    public const int Port = 8360;
    public volatile string Json = "{}";              // written by the window's thread
    public Func<string, byte[]> Order;               // path -> the answer, NULL if it can't be done now
    volatile int modulesAt = Environment.TickCount - 60000;
    TcpListener listener;
    readonly object wrongPin = new object();

    public bool On { get { return listener != null; } }

    // The modules are only measured while the phone shows them, they load the console the most
    public bool WantsModules { get { return On && Environment.TickCount - modulesAt < 5000; } }

    public void Start()
    {
        TcpListener l = new TcpListener(IPAddress.Any, Port);
        l.Start();
        listener = l;
        Thread t = new Thread(delegate()
        {
            for (;;)
            {
                TcpClient c;
                try { c = l.AcceptTcpClient(); }
                catch (SocketException) { return; }      // stopped
                catch (InvalidOperationException) { return; }
                ThreadPool.QueueUserWorkItem(delegate { Serve(c); });
            }
        });
        t.IsBackground = true;
        t.Start();
    }

    public void Stop()
    {
        if (listener != null) listener.Stop();
        listener = null;
    }

    public static string NewPin()
    {
        byte[] b = new byte[4];
        using (System.Security.Cryptography.RandomNumberGenerator g = System.Security.Cryptography.RandomNumberGenerator.Create()) g.GetBytes(b);
        return (BitConverter.ToUInt32(b, 0) % 1000000).ToString("000000");
    }

    // The addresses that the phone can reach: a card with a router, not the cable to the console
    public static string Addresses()
    {
        List<string> all = new List<string>();
        foreach (NetworkInterface card in NetworkInterface.GetAllNetworkInterfaces())
        {
            if (card.OperationalStatus != OperationalStatus.Up || card.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
            IPInterfaceProperties p = card.GetIPProperties();
            bool router = false;
            foreach (GatewayIPAddressInformation g in p.GatewayAddresses)
                if (g.Address.AddressFamily == AddressFamily.InterNetwork && !g.Address.Equals(IPAddress.Any)) router = true;
            foreach (UnicastIPAddressInformation a in p.UnicastAddresses)
                if (router && a.Address.AddressFamily == AddressFamily.InterNetwork) all.Add("http://" + a.Address + ":" + Port);
        }
        return all.Count == 0 ? L.T("A PC nincs wifin vagy routeren.", "The PC is not on a Wi-Fi or router.") : string.Join("\r\n", all.ToArray());
    }

    void Serve(TcpClient c)
    {
        try
        {
            using (c)
            {
                c.ReceiveTimeout = c.SendTimeout = 5000;
                Stream stream = c.GetStream();
                StringBuilder request = new StringBuilder();
                while (request.Length < 8192 && !request.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    int b = stream.ReadByte();
                    if (b < 0) return;
                    request.Append((char)b);
                }
                string[] lines = request.ToString().Split(new string[] { "\r\n" }, StringSplitOptions.None), first = lines[0].Split(' ');
                if (first.Length != 3) return;
                string path = first[1], pin = "";
                foreach (string h in lines)
                    if (h.StartsWith("X-Pin:", StringComparison.OrdinalIgnoreCase)) pin = h.Substring(6).Trim();

                if (first[0] == "GET" && path == "/") { Answer(stream, "200 OK", "text/html; charset=utf-8", Page()); return; }
                if (first[0] == "GET" && path == "/icon.png") { Answer(stream, "200 OK", "image/png", Resource("phone.png")); return; }
                if (pin != L.Pin)
                {
                    if (pin != "") lock (wrongPin) Thread.Sleep(1000);       // one guess a second, for all together
                    Answer(stream, "403 Forbidden", "text/plain", new byte[0]);
                    return;
                }
                if (path == "/data?modules") modulesAt = Environment.TickCount;
                if (first[0] == "GET" && path.StartsWith("/data")) { Answer(stream, "200 OK", "application/json", Encoding.UTF8.GetBytes(Json)); return; }
                byte[] answer;
                try { answer = first[0] == "POST" ? Order(path) : null; }
                catch (PatchError e) { Answer(stream, "500 Internal Server Error", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes(e.Message)); return; }
                Answer(stream, answer == null ? "503 Service Unavailable" : "200 OK", path.StartsWith("/shot") ? "image/png" : "text/plain; charset=utf-8", answer ?? new byte[0]);
            }
        }
        catch (IOException) { }                      // the phone went away
        catch (ObjectDisposedException) { }
        catch (InvalidOperationException) { }        // the window is already closed
    }

    static void Answer(Stream stream, string status, string type, byte[] body)
    {
        byte[] head = Encoding.ASCII.GetBytes("HTTP/1.1 " + status + "\r\nContent-Type: " + type + "\r\nContent-Length: " + body.Length +
            "\r\nCache-Control: no-store\r\nX-Content-Type-Options: nosniff\r\nX-Frame-Options: DENY\r\nConnection: close\r\n\r\n");
        stream.Write(head, 0, head.Length);
        stream.Write(body, 0, body.Length);
    }

    // Its texts are written as {{Hungarian|English}}
    static byte[] Page()
    {
        return Encoding.UTF8.GetBytes(Regex.Replace(Encoding.UTF8.GetString(Resource("phone.html")), @"\{\{(.*?)\|(.*?)\}\}", L.Hungarian ? "$1" : "$2"));
    }

    static byte[] Resource(string name)
    {
        using (Stream s = typeof(Phone).Assembly.GetManifestResourceStream(name))
        using (MemoryStream m = new MemoryStream()) { s.CopyTo(m); return m.ToArray(); }
    }

    public static string Quote(string s)
    {
        StringBuilder b = new StringBuilder("\"");
        foreach (char c in s)
            if (c < 32 || c == '"' || c == '\\') b.Append("\\u" + ((int)c).ToString("x4")); else b.Append(c);
        return b.Append('"').ToString();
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
        bool memory = data.Memory >= 0;
        Gauge(g, new RectangleF(2 * (third + gap), top, third, 170), L.T("MEMÓRIA", "MEMORY"),
            data.Memory, Look.Orange,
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
    readonly string[] names = { "CPU", "GPU", L.T("Memória", "Memory") };
    static readonly Color[] colors = { Look.Green, Look.Blue, Look.Orange };
    readonly Button[] shown = new Button[3];         // each turns its line on or off

    public GraphView(Data d) : base(d)
    {
        for (int i = 0; i < 3; i++)
        {
            int line = i;
            Button b = shown[i] = Look.Button("", 150);
            b.Location = new Point(54 + i * 158, 12);
            b.Click += delegate { L.Lines ^= 1 << line; Invalidate(); };
            Controls.Add(b);
        }
    }

    protected override void OnInvalidated(InvalidateEventArgs e)
    {
        base.OnInvalidated(e);
        int[] now = { data.Cpu, data.Gpu, data.Memory };
        for (int i = 0; i < 3; i++)
        {
            if (shown[i] == null) return;            // still being made
            string text = names[i] + "  " + (now[i] < 0 ? "-" : now[i] + "%");
            bool on = (L.Lines & 1 << i) != 0;
            Color color = on ? colors[i] : Look.Dim, back = on ? Look.Track : Look.Back;
            if (shown[i].Text != text) shown[i].Text = text;
            if (shown[i].ForeColor != color) shown[i].ForeColor = color;
            if (shown[i].BackColor != back) shown[i].BackColor = back;
        }
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        Graphics g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        Look.Round(g, Look.Card, new RectangleF(0, 0, Width, Height), 8);
        RectangleF r = new RectangleF(54, 64, Width - 74, Height - 100);
        using (Pen grid = new Pen(Look.Track))
            for (int i = 0; i <= 4; i++)
            {
                float y = r.Y + r.Height * i / 4;
                g.DrawLine(grid, r.X, y, r.Right, y);
                Write(g, 100 - i * 25 + "%", Small, Look.Dim, new RectangleF(4, y - 10, 44, 20), StringAlignment.Far);
            }
        Write(g, L.T("az utolsó kb. 5 perc", "about the last 5 minutes"), Small, Look.Dim, new RectangleF(r.X, r.Bottom + 8, r.Width, 20), StringAlignment.Far);
        List<int>[] lines = { data.CpuHistory, data.GpuHistory, data.MemoryHistory };
        for (int i = 0; i < 3; i++) if ((L.Lines & 1 << i) != 0) Line(g, r, lines[i], colors[i]);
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
    public readonly List<double> fps = new List<double>();  // one a second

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
        if (HeaderStyle != ColumnHeaderStyle.Clickable) return;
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
        FitLast();
    }

    // Also after a change of the items: a scroll bar takes some of the width
    public void FitLast()
    {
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
        Columns[Columns.Count - 1].Width = 20;       // or the new scroll bar makes one at the bottom too
        Items.Clear();
        Items.AddRange(items.ToArray());
        EndUpdate();
        FitLast();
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
    readonly Label other = new Label();              // beside the title of the first page
    readonly View gauges, graph;
    bool graphOn;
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
    readonly Phone phone = new Phone();
    string phoneModules = "[]";
    readonly Button phoneOn = Look.Button("", 220);
    readonly TextBox phoneText = new TextBox();
    Button phoneMenu;
    readonly TextBox patchSearch = new TextBox(), patchAbout = new TextBox();
    readonly DarkList patchFiles = new DarkList(":24", L.T("Játék:196", "Game:196"), L.T("Frissítés:100", "Update:100")), patchList = new DarkList("Patch:300");
    readonly Button patchSettings = Look.Button(L.T("XPatch360 beállításai", "XPatch360 settings"), 180),
        dump = Look.Button(L.T("A következő játék kódjának mentése", "Dump the next game I start"), 240);
    readonly Label patchNote = new Label();
    readonly Panel settingsPanel = new Panel();
    readonly CheckBox[] switches = new CheckBox[4];
    readonly ComboBox logSize = new ComboBox();
    List<PatchFile> files;                           // NULL until the list was read
    string patchFile = "", patchCount = "", runningId = "";
    readonly List<string> opened = new List<string>();     // title IDs whose files are shown
    bool hasXPatch;                                  // else there is no page for its patches
    bool filling, patchBusy;                         // filling: the program changes a list, not the user
    readonly Queue<Action<Xbdm>> jobs = new Queue<Action<Xbdm>>();
    Shot shot;
    Thread worker;
    volatile bool stop;
    volatile int changedAt;                          // when another program started
    volatile bool readLater;
    List<Module> ranges;                             // only for the worker thread, like the next two
    string titleFile = "", titleName;                // titleName: NULL until it was asked
    readonly Dictionary<string, string> owners = new Dictionary<string, string>();   // thread -> module
    const int ThreadsAt = 1, ModulesAt = 2, PatchesAt = 3;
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
        MinimumSize = new Size(860, 680);
        Look.Dark(this);

        side.Dock = DockStyle.Left;
        side.Width = 200;
        side.BackColor = Look.Side;
        content.Dock = DockStyle.Fill;
        content.Padding = new Padding(20, 60, 20, 20);
        heading.Location = new Point(18, 14);
        heading.AutoSize = true;
        heading.Click += delegate { if (page == 0) ShowGraph(!graphOn); };
        other.AutoSize = true;
        other.ForeColor = Look.Green;
        other.Cursor = Cursors.Hand;
        other.Click += delegate { ShowGraph(!graphOn); };
        content.Controls.Add(other);
        heading.Font = new Font("Segoe UI Semibold", 15);
        content.Controls.Add(heading);
        program.SetBounds(content.Width - 440, 14, 420, 34);
        program.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        program.TextAlign = ContentAlignment.TopRight;
        program.AutoEllipsis = true;
        program.Font = heading.Font;
        content.Controls.Add(program);
        heading.BringToFront();
        other.BringToFront();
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

        Panel info = new Panel();
        gauges = new InfoView(data);
        graph = new GraphView(data);
        gauges.Dock = graph.Dock = DockStyle.Fill;
        graph.Visible = false;
        info.Controls.Add(gauges);
        info.Controls.Add(graph);
        AddPage(L.T("Konzol infó", "Console info"), info);
        AddPage(L.T("Szálak", "Threads"), threads);
        AddPage(L.T("Modulok", "Modules"), modules);
        AddPage(L.T("Patchek", "Patches"), PatchPage());
        AddPage(L.T("Képernyőkép", "Screenshot"), ShotPage());
        AddPage(L.T("Extrák", "Extras"), ExtrasPage());
        AddPage(L.T("Telefon", "Phone"), PhonePage());

        refresh.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        refresh.Location = new Point(content.Width - 130, 14);
        refresh.Click += delegate { if (page == PatchesAt) ReadFiles(true); else ReadPage(); };
        content.Controls.Add(refresh);
        refresh.BringToFront();

        Panel bottom = new Panel();
        bottom.Dock = DockStyle.Bottom;
        bottom.Height = 308;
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
        state.AutoEllipsis = true;
        state.Text = L.T("Nincs csatlakozva", "Not connected");
        state.TextChanged += delegate { TellPhone(); };
        bottom.Controls.AddRange(new Control[] { home, restart, ip, address, connect, state });
        phoneMenu = menu[menu.Count - 1];
        phoneMenu.SetBounds(12, 230, 176, 30);
        phoneMenu.TextAlign = ContentAlignment.MiddleCenter;
        phoneMenu.Font = Font;
        bottom.Controls.Add(phoneMenu);              // not a view of the console, so not in the menu
        SetPhone();
        bottom.Controls.Add(Language("Magyar", true, 12));
        bottom.Controls.Add(Language("English", false, 102));
        side.Controls.Add(bottom);

        AcceptButton = connect;
        address.Text = L.Address;
        FormClosing += delegate { stop = true; phone.Stop(); L.Save(); };
        threads.SortBy(DarkList.CpuColumn, true);
        Open(0);
        ShowXPatch(false);
        Online(false);
    }

    Button Language(string name, bool hungarian, int x)
    {
        Button b = Look.Button(name, 86);
        b.SetBounds(x, 270, 86, 28);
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
        b.Name = name;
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

    Control PhonePage()
    {
        Panel p = new Panel();
        phoneOn.Location = new Point(0, 0);
        phoneOn.Click += delegate { L.Phone = !phone.On; SetPhone(); L.Save(); };
        phoneText.SetBounds(0, 50, 620, 400);
        phoneText.Multiline = phoneText.ReadOnly = true;
        phoneText.BorderStyle = BorderStyle.None;
        phoneText.BackColor = Look.Back;
        phoneText.ForeColor = Look.Text;
        phoneText.Font = new Font("Segoe UI", 12);
        p.Controls.Add(phoneOn);
        p.Controls.Add(phoneText);
        phone.Order = PhoneOrder;
        return p;
    }

    void SetPhone()
    {
        phone.Stop();
        string error = "";
        if (L.Phone)
        {
            if (L.Pin == "") L.Pin = Phone.NewPin();
            try { phone.Start(); }
            catch (SocketException e) { error = L.T("Nem sikerült elindítani: ", "Could not start: ") + e.Message + "\r\n\r\n"; }
        }
        TellPhone();
        phoneOn.Text = phone.On ? L.T("Telefonos oldal leállítása", "Stop the phone page") : L.T("Telefonos oldal indítása", "Start the phone page");
        phoneOn.ForeColor = phone.On ? Look.Red : Look.Green;
        phoneMenu.Text = phone.On ? L.T("Telefon: bekapcsolva", "Phone: on") : L.T("Telefon: kikapcsolva", "Phone: off");
        phoneText.Text = !phone.On ? error + L.T("Bekapcsolva a telefonod böngészőjében is látod és vezérelheted a konzolt.", "Turn it on to see and control the console in your phone's browser too.") :
            L.T("Cím a telefon böngészőjébe:", "Address for the phone's browser:") + "\r\n" + Phone.Addresses() + "\r\n\r\n" + L.T("PIN-kód:  ", "PIN code:  ") + L.Pin + "\r\n\r\n" +
            L.T("A telefon legyen ugyanazon a wifin, mint a PC. Ha a Windows tűzfala kérdez, engedélyezd.\r\nIkon iPhone-on: Safariban Megosztás > Főképernyőhöz adás, webappként megnyitva.",
                "The phone must be on the same Wi-Fi as the PC. If the Windows firewall asks, allow it.\r\nIcon on iPhone: in Safari, Share > Add to Home Screen, with Open as Web App on.") +
            "\r\n\r\n" + L.T("Csak otthoni hálózaton használd, a kapcsolat nem titkosított.", "Only use it on your home network, the connection is not encrypted.");
    }

    // Runs on a thread of the phone page. NULL if it can't be done now.
    byte[] PhoneOrder(string path)
    {
        byte[] done = new byte[0];
        if (path == "/connect") { Ui(delegate { if (worker == null) Start(); }); return done; }
        string order = path.Split('?')[0], value = path.IndexOf('?') < 0 ? "" : path.Substring(path.IndexOf('?') + 1);
        if (order == "/note") { string text = Uri.UnescapeDataString(value); Ui(delegate { remark.Text = text.Length > 80 ? text.Substring(0, 80) : text; TellPhone(); }); return done; }
        if (order == "/clear") { Ui(delegate { fpsList.Items.Clear(); fpsGraph.Clear(); TellPhone(); }); return done; }
        if (path == "/fps?off") { Ui(delegate { Logging(false); }); return done; }
        if (!data.Connected) return null;
        if (path == "/fps?on") { Ui(delegate { Logging(true); }); return done; }
        if (order == "/patches") return Wait(delegate(Xbdm x) { return Patches.ListJson(x, value == "fresh"); });
        if (order == "/patch") return Wait(delegate(Xbdm x) { return Patches.Json(Patches.Open(x, Uri.UnescapeDataString(value))); });
        if (path == "/settings") return Wait(delegate(Xbdm x) { return Patches.Json(Patches.Settings(x)); });
        if (path == "/dump") return Wait(delegate(Xbdm x) { Patches.DumpNext(x); return done; });
        string[] v = value.Split('&');
        int number;
        if (order == "/setting")                     // /setting?<key>&<value>
            return v.Length != 2 || !int.TryParse(v[1], out number) ? null : Wait(delegate(Xbdm x) { return Patches.Json(Patches.SetSetting(x, v[0], number)); });
        if (order == "/set")                         // /set?<number>&<on or off>&<file>
            return v.Length != 3 || !int.TryParse(v[0], out number) || v[1] != "on" && v[1] != "off" ? null :
                Wait(delegate(Xbdm x) { return Patches.Json(Patches.Set(x, Uri.UnescapeDataString(v[2]), number, v[1] == "on")); });
        if (path == "/dashboard") { Do(delegate(Xbdm x) { x.Send("dashboard"); }); return done; }
        if (path == "/restart") { Restart(); return done; }
        if (path != "/shot" && path != "/shot?swap") return null;
        return Wait(delegate(Xbdm x)
        {
            Shot s = Grab(x);
            if (s == null) return null;
            using (Bitmap b = s.ToBitmap(path == "/shot?swap"))
            using (MemoryStream m = new MemoryStream()) { b.Save(m, ImageFormat.Png); return m.ToArray(); }
        });
    }

    // Lets the thread that talks to the console do it, and waits for the answer
    byte[] Wait(Func<Xbdm, byte[]> job)
    {
        byte[] answer = null;
        PatchError error = null;
        ManualResetEvent ready = new ManualResetEvent(false);
        Do(delegate(Xbdm x)
        {
            try { answer = job(x); }
            catch (PatchError e) { error = e; }
            finally { ready.Set(); }
        });
        for (int i = 0; !ready.WaitOne(250); i++) if (i == 360 || !data.Connected) return null;     // the jobs are dropped with the connection
        if (error != null) throw error;
        return answer;
    }

    // What the phone page shows. Called on the window's thread, after every change.
    void TellPhone()
    {
        if (!phone.On) return;
        StringBuilder log = new StringBuilder();
        for (int i = Math.Max(fpsList.Items.Count - 50, 0); i < fpsList.Items.Count; i++)
        {
            log.Append(log.Length == 0 ? "[" : ",[");
            for (int c = 0; c < fpsList.Items[i].SubItems.Count; c++) log.Append((c == 0 ? "" : ",") + Phone.Quote(fpsList.Items[i].SubItems[c].Text));
            log.Append("]");
        }
        phone.Json = "{\"lang\":\"" + (L.Hungarian ? "hu" : "en") + "\",\"connected\":" + (data.Connected ? "true" : "false") + ",\"xpatch\":" + (hasXPatch ? "true" : "false") + ",\"idle\":" + (worker == null ? "true" : "false") +
            ",\"state\":" + Phone.Quote(state.Text) + ",\"name\":" + Phone.Quote(program.Text) + ",\"cpu\":" + data.Cpu + ",\"gpu\":" + data.Gpu +
            ",\"hw\":[" + string.Join(",", data.Hw) + "],\"temps\":[" + string.Join(",", data.Temps) + "],\"totalKb\":" + data.TotalKb +
            ",\"freeKb\":" + data.FreeKb + ",\"width\":" + data.Width + ",\"height\":" + data.Height +
            ",\"modules\":" + phoneModules + ",\"logging\":" + (logging ? "true" : "false") + ",\"note\":" + Phone.Quote(remark.Text) + ",\"log\":[" + log + "],\"fps\":[" +
            string.Join(",", fpsGraph.fps.ConvertAll(delegate(double v) { return v.ToString("0.0", CultureInfo.InvariantCulture); }).ToArray()) + "],\"cpuHistory\":[" + string.Join(",", data.CpuHistory) +
            "],\"gpuHistory\":[" + string.Join(",", data.GpuHistory) + "]}";
    }

    // --- the patches and the settings of XPatch360

    static CheckBox Check(string text, string about, int y, Control parent)
    {
        CheckBox c = new Switch();
        c.Text = text;
        c.AutoCheck = false;                         // changes when the console has it
        c.Font = new Font("Segoe UI", 10);
        c.SetBounds(0, y, 240, 24);
        Label l = new Label();
        l.Text = about;
        l.ForeColor = Look.Dim;
        l.SetBounds(39, y + 24, 200, 46);
        parent.Resize += delegate { l.Width = parent.ClientSize.Width - 39; };
        parent.Controls.Add(c);
        parent.Controls.Add(l);
        return c;
    }

    Control PatchPage()
    {
        Panel p = new Panel(), gap = new Panel(), bar = new Panel();
        patchFiles.Dock = DockStyle.Left;
        patchFiles.Width = 340;
        gap.Dock = DockStyle.Left;
        gap.Width = 12;
        patchSearch.SetBounds(0, 20, 340, 24);
        patchSearch.BorderStyle = BorderStyle.FixedSingle;
        patchSearch.BackColor = Look.Card;
        patchSearch.ForeColor = Look.Text;
        patchSearch.TextChanged += delegate { ShowFiles(); };
        patchSearch.Enter += delegate { AcceptButton = null; };    // Enter would disconnect
        patchSearch.Leave += delegate { AcceptButton = connect; };
        patchFiles.HeaderStyle = ColumnHeaderStyle.Nonclickable;   // the running game is first
        patchFiles.MultiSelect = false;
        patchFiles.ShowItemToolTips = true;          // long names are cut
        patchFiles.MouseClick += delegate(object o, MouseEventArgs e) { if (e.Button == MouseButtons.Left) ClickFile(patchFiles.GetItemAt(e.X, e.Y)); };
        patchFiles.KeyDown += delegate(object o, KeyEventArgs e)
        {
            if ((e.KeyCode == Keys.Space || e.KeyCode == Keys.Enter) && patchFiles.SelectedItems.Count > 0) ClickFile(patchFiles.SelectedItems[0]);
        };
        patchFiles.Enter += delegate { AcceptButton = null; };
        patchFiles.Leave += delegate { AcceptButton = connect; };

        bar.Dock = DockStyle.Top;
        bar.Height = 54;
        patchSettings.Location = new Point(content.Width - 318, 14);
        patchSettings.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        content.Controls.Add(patchSettings);
        patchSettings.Click += delegate { if (settingsPanel.Visible) ShowSettings(false); else ReadSettings(); };
        patchNote.SetBounds(352, 14, 200, 36);
        patchNote.TextAlign = ContentAlignment.BottomLeft;
        patchNote.AutoEllipsis = true;
        patchNote.ForeColor = Look.Dim;
        Label search = new Label();
        search.Text = L.T("Keresés az összes játékban:", "Search in all games:");
        search.ForeColor = Look.Dim;
        search.SetBounds(0, 0, 300, 18);
        bar.Controls.AddRange(new Control[] { patchSearch, patchNote, search });

        patchList.OwnerDraw = false;                 // has no header to paint, but check boxes
        patchList.HeaderStyle = ColumnHeaderStyle.None;
        patchList.CheckBoxes = true;
        patchList.MultiSelect = false;
        patchList.ItemCheck += delegate(object o, ItemCheckEventArgs e)
        {
            if (filling) return;
            bool on = e.NewValue == CheckState.Checked;
            Patch patch = (Patch)patchList.Items[e.Index].Tag;
            if (on == patch.On) return;              // Windows sets it by itself, not the user
            e.NewValue = e.CurrentValue;             // changes when the console has it
            string file = patchFile;
            if (patchBusy || !patch.CanSwitch) return;
            patchNote.Text = L.T("Mentés a konzolra...", "Saving to the console...");
            AskConsole(delegate(Xbdm x) { return Patches.Set(x, file, patch.Index, on); }, delegate(List<Patch> now) { if (file == patchFile) ShowPatches(now); });
        };
        patchList.SelectedIndexChanged += delegate { ShowAbout(); };
        patchAbout.Dock = DockStyle.Bottom;
        patchAbout.Height = 130;
        patchAbout.Multiline = patchAbout.ReadOnly = true;
        patchAbout.ScrollBars = ScrollBars.Vertical;
        patchAbout.BorderStyle = BorderStyle.None;
        patchAbout.BackColor = Look.Back;
        patchAbout.ForeColor = Look.Text;
        Look.Dark(patchAbout);

        settingsPanel.Dock = DockStyle.Fill;
        settingsPanel.AutoScroll = true;
        settingsPanel.Visible = false;
        string[] texts = {
            L.T("Értesítések", "Notifications"), L.T("Üzenet a képernyőn, amikor egy játék elindul.", "A message on the screen when a game starts."),
            L.T("Teljes napló", "Full log"), L.T("Kikapcsolva csak a hibákat írja a naplóba.", "Off: only errors are written to the log."),
            "Early patching", L.T("A játék első utasítása előtt patchel. Az „early patching required” jelölésű patchekhez kell.", "Patches before the game's first instruction. Needed for patches marked \"early patching required\"."),
            L.T("Debug mód", "Debug mode"), L.T("Memóriamentés patchek készítéséhez.", "Memory dumps for making patches.") };
        for (int i = 0; i < 4; i++)
        {
            string key = Patches.Switches[i];
            CheckBox c = switches[i] = Check(texts[i * 2], texts[i * 2 + 1], i * 72, settingsPanel);
            c.Click += delegate { Change(key, c.Checked ? 0 : 1); };
        }
        Label size = new Label();
        size.Text = L.T("Napló mérete legfeljebb (KB):", "Largest log size (KB):");
        size.SetBounds(0, 294, 178, 20);
        logSize.SetBounds(178, 291, 64, 26);
        logSize.DropDownStyle = ComboBoxStyle.DropDownList;
        logSize.FlatStyle = FlatStyle.Flat;
        logSize.BackColor = Look.Track;
        logSize.ForeColor = Look.Text;
        logSize.SelectedIndexChanged += delegate { if (!filling && logSize.SelectedItem != null) Change("log_max_kb", int.Parse(logSize.SelectedItem.ToString())); };
        dump.Location = new Point(0, 334);
        dump.Click += delegate
        {
            AskConsole(delegate(Xbdm x) { Patches.DumpNext(x); return true; },
                delegate(bool ok) { patchNote.Text = L.T("A következő játék kódját elmenti, amit elindítasz.", "The code of the next game you start will be dumped."); });
        };
        settingsPanel.Controls.AddRange(new Control[] { size, logSize, dump });

        p.Resize += delegate                         // a larger window gives the names more space
        {
            int w = Math.Max(340, Math.Min(p.Width * 42 / 100, 560));
            patchFiles.Width = patchSearch.Width = w;
            patchFiles.Columns[1].Width = w - 144;
            patchFiles.FitLast();
            patchNote.Left = w + 12;
            patchNote.Width = bar.Width - patchNote.Left;
        };
        p.Controls.Add(settingsPanel);
        p.Controls.Add(patchList);
        p.Controls.Add(patchAbout);
        p.Controls.Add(gap);
        p.Controls.Add(patchFiles);
        p.Controls.Add(bar);
        return p;
    }

    // One question at a time to the thread that talks to the console. Done runs on the window's thread.
    void AskConsole<T>(Func<Xbdm, T> job, Action<T> done)
    {
        if (patchBusy || !data.Connected) return;
        patchBusy = true;
        Do(delegate(Xbdm x)
        {
            T answer = default(T);
            string error = null;
            try { answer = job(x); }
            catch (PatchError e) { error = e.Message; }
            Ui(delegate
            {
                patchBusy = false;
                if (error == null) { done(answer); return; }
                patchNote.Text = error;
                filling = true;
                foreach (ListViewItem item in patchList.Items) item.Checked = ((Patch)item.Tag).On;
                filling = false;
                MessageBox.Show(this, error, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            });
        });
    }

    void ReadFiles(bool fresh)
    {
        if (patchBusy) return;
        if (files == null || fresh) patchNote.Text = L.T("Lista olvasása...", "Reading the list...");
        string id = "";
        int from = 0;
        AskConsole(delegate(Xbdm x) { return Patches.List(x, fresh, out id, out from); }, delegate(List<PatchFile> all)
        {
            bool same = files == all && runningId == id;
            files = all;
            runningId = id;
            if (!same) ShowFiles();
            if (settingsPanel.Visible) patchNote.Text = "";
            else if (patchFile != "") patchNote.Text = patchCount;
            else patchNote.Text = from == 0 ? L.T("Telepített játékok, amikhez van patch.", "Installed games that have patches.") : from == 3 ?
                L.T("Telepített játékok, a legutóbb mentett lista. Új játék után az Aurorában, bekapcsolt FTP-vel frissíts.", "Installed games, the list saved last time. After adding a game, refresh in Aurora with FTP on.") : from == 1 ?
                L.T("Az Aurora listáját nem értem el, letörölt játékok is lehetnek itt. Az Aurorában kapcsold be az FTP-t, és frissíts.", "Aurora's list is out of reach, deleted games may be here too. Turn on FTP in Aurora and refresh.") :
                L.T("Az Aurora listáját nem értem el, ezeket az XPatch360 már látta futni.", "Aurora's list is out of reach, these are games XPatch360 has seen running.");
        });
    }

    // One row for a game. More than one file opens under it, the only file of a game is opened at once.
    void ShowFiles()
    {
        if (files == null) return;
        string find = patchSearch.Text.Trim();
        List<ListViewItem> items = new List<ListViewItem>();
        foreach (bool now in new bool[] { true, false })
            for (int i = 0, next; i < files.Count; i = next)       // the files of a game are beside each other
            {
                PatchFile f = files[i];
                for (next = i + 1; next < files.Count && files[next].Id == f.Id; ) next++;
                if (f.Id == runningId != now || !(find == "" ? now || f.Installed : (f.Title + " " + f.Id).IndexOf(find, StringComparison.CurrentCultureIgnoreCase) >= 0)) continue;
                bool one = next == i + 1;
                ListViewItem item = DarkList.Item(one ? f.File : f.Id, one ? "" : opened.Contains(f.Id) ? "▼" : "►", f.Title, one ? f.Label : next - i + L.T(" fájl", " files"));
                item.ToolTipText = f.Title;
                if (now) item.ForeColor = Look.Green;
                items.Add(item);
                if (!one && opened.Contains(f.Id)) items.AddRange(FileRows(f.Id));
            }
        patchFiles.Fill(items);
        MarkFile();
    }

    List<ListViewItem> FileRows(string id)
    {
        return files.FindAll(delegate(PatchFile f) { return f.Id == id; }).ConvertAll(delegate(PatchFile f)
        {
            ListViewItem item = DarkList.Item(f.File, "", "      " + f.Label, "");
            item.ToolTipText = f.Label;
            return item;
        });
    }

    void ClickFile(ListViewItem item)
    {
        if (item == null || files == null) return;
        if (item.Name.Length > 8) { OpenPatchFile(item.Name); return; }    // else it is a title ID
        List<ListViewItem> rows = FileRows(item.Name);
        patchFiles.BeginUpdate();                    // only these rows change, so the list doesn't jump
        patchFiles.Columns[2].Width = 20;            // FitLast sets it
        if (opened.Remove(item.Name)) for (int i = 0; i < rows.Count; i++) patchFiles.Items.RemoveAt(item.Index + 1);
        else
        {
            opened.Add(item.Name);
            for (int i = 0; i < rows.Count; i++) patchFiles.Items.Insert(item.Index + 1 + i, rows[i]);
        }
        item.Text = opened.Contains(item.Name) ? "▼" : "►";
        MarkFile();
        patchFiles.EndUpdate();
        patchFiles.FitLast();
    }

    // The open file keeps a color of its own, a selection fades when the list loses the focus
    void MarkFile()
    {
        foreach (ListViewItem item in patchFiles.Items) item.BackColor = item.Name == patchFile ? Look.Track : Look.Card;
    }

    void OpenPatchFile(string file)
    {
        if (patchBusy) return;
        patchNote.Text = L.T("Fájl olvasása...", "Reading the file...");
        AskConsole(delegate(Xbdm x) { return Patches.Open(x, file); }, delegate(List<Patch> patches) { patchFile = file; MarkFile(); ShowSettings(false); ShowPatches(patches); });
    }

    void ShowPatches(List<Patch> patches)
    {
        int selected = patchList.SelectedIndices.Count == 0 ? -1 : patchList.SelectedIndices[0], on = 0;
        List<ListViewItem> items = new List<ListViewItem>();
        foreach (Patch p in patches)
        {
            ListViewItem item = new ListViewItem(p.Name);
            item.Tag = p;
            item.Checked = p.On;
            if (p.Clash != "") item.ForeColor = Look.Orange;
            if (p.On) on++;
            items.Add(item);
        }
        filling = true;
        patchList.Fill(items);
        for (int i = 0; i < items.Count; i++) patchList.Items[i].Checked = patches[i].On;
        if (selected >= 0 && selected < items.Count) patchList.Items[selected].Selected = true;
        filling = false;
        ShowAbout();
        PatchFile open = files == null ? null : files.Find(delegate(PatchFile f) { return f.File == patchFile; });
        patchCount = (open == null ? "" : open.Title + ", " + open.Label + ": ") + on + L.T(" bekapcsolva, összesen ", " on, ") + patches.Count + L.T(". A játék következő indításakor lép életbe.", " in total. Takes effect the next time the game starts.");
        patchNote.Text = patchCount;
    }

    void ShowAbout()
    {
        if (filling) return;
        Patch p = patchList.SelectedItems.Count == 0 ? null : (Patch)patchList.SelectedItems[0].Tag;
        patchAbout.Text = p == null ? patchList.Items.Count == 0 ? "" : L.T("Kattints egy patchre a leírásához. A pipa kapcsolja ki vagy be.", "Click a patch for its description. The check box turns it on or off.") :
            (p.Name + "\n" + (p.Clash == "" ? "" : L.T("Ütközik ezzel: ", "Conflicts with: ") + p.Clash + L.T(". Csak az egyik működhet.\n", ". Only one of them can work.\n")) +
            p.Desc + (p.Author == "" ? "" : "\n" + p.Author)).Replace("\n", "\r\n");
    }

    void ReadSettings()
    {
        patchNote.Text = L.T("Beállítások olvasása...", "Reading the settings...");
        AskConsole<Dictionary<string, int>>(Patches.Settings, delegate(Dictionary<string, int> s) { ShowSettings(true); FillSettings(s); });
    }

    void Change(string key, int value)
    {
        if (patchBusy) return;
        patchNote.Text = L.T("Mentés a konzolra...", "Saving to the console...");
        AskConsole(delegate(Xbdm x) { return Patches.SetSetting(x, key, value); }, FillSettings);
    }

    void FillSettings(Dictionary<string, int> s)
    {
        filling = true;
        for (int i = 0; i < 4; i++) switches[i].Checked = s[Patches.Switches[i]] == 1;
        logSize.Items.Clear();
        foreach (int kb in Patches.LogSizes) logSize.Items.Add(kb.ToString());
        if (!logSize.Items.Contains(s["log_max_kb"].ToString())) logSize.Items.Add(s["log_max_kb"].ToString());
        logSize.SelectedItem = s["log_max_kb"].ToString();
        dump.Visible = s["debug"] == 1;
        filling = false;
        patchNote.Text = L.T("A következő játékindítástól érvényes, a napló mérete a konzol indulásakor.", "Used from the next game start, the log size from the next boot.");
    }

    void ShowSettings(bool on)
    {
        settingsPanel.Visible = on;
        patchList.Visible = patchAbout.Visible = !on;
        patchSettings.ForeColor = on ? Look.Green : Look.Text;
        if (!on) patchNote.Text = patchCount;
    }

    // After losing the console: what is on the page may be old
    void ClearPatches()
    {
        patchBusy = false;
        files = null;
        patchFile = patchCount = patchNote.Text = "";
        filling = true;
        patchFiles.Items.Clear();
        patchList.Items.Clear();
        opened.Clear();
        filling = false;
        ShowAbout();
        ShowSettings(false);
    }

    void Logging(bool on)
    {
        logging = on;
        TellPhone();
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
            if (fps > 0 || fpsGraph.fps.Count > 0) fpsGraph.Add(fps);     // the first answer has no frames yet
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
                Shot s = Grab(x);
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

    static Shot Grab(Xbdm x)
    {
        List<string> perf = x.Send("perfinfo");
        Shot s = x.Screenshot();
        int shown = perf == null ? 0 : (int)Xbdm.Number(perf[0], "width");
        if (s != null && shown > s.Width - 32 && shown < s.Width) s.Shown = shown;
        return s;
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

    // The page of XPatch360's patches is only in the menu if the console has it
    void ShowXPatch(bool has)
    {
        hasXPatch = has;
        int y = 60;
        for (int i = 0; i < menu.Count; i++)
        {
            if (menu[i] == phoneMenu) continue;
            menu[i].Visible = i != PatchesAt || has;
            menu[i].Top = y;
            if (i != PatchesAt || has) y += 42;
        }
        if (!has && page == PatchesAt) Open(0);
        TellPhone();
    }

    // A click on the title of the first page changes between the gauges and the graph
    void ShowGraph(bool on)
    {
        graphOn = on;
        graph.Visible = on;
        gauges.Visible = !on;
        graph.Invalidate();
        Title();
    }

    void Title()
    {
        heading.Text = page == 0 && graphOn ? L.T("Grafikon", "Graph") : menu[page].Name;
        heading.Cursor = page == 0 ? Cursors.Hand : Cursors.Default;
        other.Visible = page == 0;
        other.Text = graphOn ? L.T("‹ mérők", "‹ gauges") : L.T("grafikon ›", "graph ›");
        other.Location = new Point(heading.Right + 4, 24);
        program.Left = other.Right + 10;
        program.Width = content.Width - 20 - program.Left;
    }

    void Open(int index)
    {
        page = index;
        for (int i = 0; i < pages.Count; i++)
        {
            pages[i].Visible = i == index;
            menu[i].BackColor = i == index ? Look.Card : menu[i] == phoneMenu ? Look.Track : Look.Side;
            menu[i].ForeColor = i == index ? Look.Green : Look.Text;
        }
        Title();
        patchSettings.Visible = index == PatchesAt;
        refresh.Visible = index == ThreadsAt || index == ModulesAt || index == PatchesAt;
        program.Visible = index == 0;
        ReadPage();
    }

    // The lists are only read when they are on the screen
    void ReadPage()
    {
        if (data.Connected && page == PatchesAt) ReadFiles(false);
        if (!data.Connected || (page != ThreadsAt && page != ModulesAt)) return;
        refresh.Enabled = false;
        lastRead = Environment.TickCount;
        bool wantThreads = page == ThreadsAt;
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
        Restart();
    }

    void Restart()
    {
        Do(delegate(Xbdm x) { x.Send("magicboot cold"); throw new IOException(L.T("a konzol újraindul", "the console is restarting")); });
    }

    void Do(Action<Xbdm> job) { lock (jobs) jobs.Enqueue(job); }

    void Online(bool on)
    {
        data.Connected = on;
        ClearPatches();
        patchSettings.Enabled = on;
        home.Enabled = restart.Enabled = refresh.Enabled = take.Enabled = on;
        if (on) { ReadPage(); return; }
        data.Clear();
        program.Text = "";
        pages[page].Invalidate(true);
    }

    public void Start()
    {
        string host = address.Text.Trim();
        stop = false;
        connect.Text = L.T("Leválasztás", "Disconnect");
        worker = new Thread(delegate() { Work(host); });
        worker.IsBackground = true;
        worker.Start();
        TellPhone();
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
                    Patches.Forget();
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
                string why = e is ObjectDisposedException || e is SocketException || e.InnerException is SocketException ? L.T("megszakadt a kapcsolat", "the connection was lost") : e.Message;
                Ui(delegate { Online(false); state.Text = L.T("Újracsatlakozás...\n(", "Reconnecting...\n(") + why + ")"; });
                lock (jobs) jobs.Clear();
                Wait(30);
                if (!stop) host = Xbdm.Find() ?? host;       // it can get another address after a restart
            }
        }
        Ui(delegate { Online(false); state.Text = end; connect.Text = L.T("Csatlakozás", "Connect"); worker = null; TellPhone(); });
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
            // looks again when another program starts: while the console boots, its disk may not be there yet
            if (last == null || changed && !hasXPatch)
            {
                bool has = Patches.Installed(x);
                Ui(delegate { ShowXPatch(has); });
            }
            if (title != last) { ranges = null; owners.Clear(); changedAt = Environment.TickCount; titleName = null; }
            last = title;
            titleFile = title.Substring(title.LastIndexOf('\\') + 1);
            if (titleFile.Equals("Aurora.xex", StringComparison.OrdinalIgnoreCase)) Patches.Aurora = title.Substring(0, title.Length - titleFile.Length);
            int shown = page;                        // it can change meanwhile
            bool ofThreads = shown == ThreadsAt, forPhone = phone.WantsModules;
            Dictionary<string, int> byThread = Settled() && (ofThreads || shown == ModulesAt || forPhone) ? ThreadLoad(x) : null;
            Dictionary<string, int> byModule = byThread != null && !ofThreads || byThread != null && forPhone ? ModuleLoad(x, byThread) : null;
            Dictionary<string, int> load = ofThreads ? byThread : shown == ModulesAt ? byModule : null;
            string modulesNow = forPhone && byModule != null ? ModulesJson(x, byModule) : "[]";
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
                phoneModules = modulesNow;
                TellPhone();
                bool complete = load == null || (ofThreads ? threads : modules).SetCpu(load);
                // another program has other threads and modules, and new ones can start any time
                if (changed || !complete && refresh.Enabled && Environment.TickCount - lastRead > 5000) ReadPage();
                pages[page].Invalidate(true);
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
    Dictionary<string, int> ModuleLoad(Xbdm x, Dictionary<string, int> byThread)
    {
        Dictionary<string, int> load = new Dictionary<string, int>();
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

    // [name, CPU %, size in KB] of every module, the busiest first
    string ModulesJson(Xbdm x, Dictionary<string, int> load)
    {
        List<Module> all = new List<Module>(Ranges(x));
        Converter<Module, int> cpu = delegate(Module m) { int v; load.TryGetValue(m.Name, out v); return v; };
        all.Sort(delegate(Module a, Module b) { int c = cpu(b).CompareTo(cpu(a)); return c != 0 ? c : b.Size.CompareTo(a.Size); });
        return "[" + string.Join(",", all.ConvertAll(delegate(Module m) { return "[" + Phone.Quote(m.Name) + "," + cpu(m) + "," + m.Size / 1024 + "]"; }).ToArray()) + "]";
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
                form.ShowXPatch(old.hasXPatch);
                form.Open(old.page);
                form.ShowGraph(old.graphOn);
            }
            if (args.Length > 0 || old != null && old.worker != null) form.Shown += delegate { form.Start(); };
            Application.Run(form);
            old = form;
        } while (old.Reopen);
    }
}
