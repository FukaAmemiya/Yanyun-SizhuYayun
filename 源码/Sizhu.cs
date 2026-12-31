using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Media;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

static class Desktop
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }

    // x64 INPUT 的键盘分支，保留联合体中鼠标结构所占的空间。
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    struct Input
    {
        [FieldOffset(0)] public uint type;
        [FieldOffset(10)] public ushort scan;
        [FieldOffset(12)] public uint flags;
    }
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out int pid);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Rect r);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
    [DllImport("user32.dll")] static extern uint SendInput(uint n, ref Input input, int size);

    public static bool Pressed(Keys key) { return GetAsyncKeyState((int)key) < 0; }

    public static bool IsCloud(IntPtr window)
    {
        int pid;
        if (window == IntPtr.Zero || GetWindowThreadProcessId(window, out pid) == 0) return false;
        using (var process = Process.GetProcessById(pid))
            return string.Equals(process.ProcessName, "yysls_cloud", StringComparison.OrdinalIgnoreCase);
    }

    public static bool FocusCloud()
    {
        IntPtr game = IntPtr.Zero;
        foreach (var process in Process.GetProcessesByName("yysls_cloud"))
        using (process)
        {
            IntPtr h = process.MainWindowHandle;
            if (h == IntPtr.Zero || IsIconic(h)) continue;
            var size = Client(h);
            if (size.Width < 960 || size.Height < 540) continue;
            if (game != IntPtr.Zero) return false;
            game = h;
        }
        return game != IntPtr.Zero && SetForegroundWindow(game) && GetForegroundWindow() == game;
    }

    public static Rectangle Client(IntPtr h)
    {
        Rect r;
        var p = new Point();
        if (!GetClientRect(h, out r) || !ClientToScreen(h, ref p)) return Rectangle.Empty;
        return new Rectangle(p.X, p.Y, r.Right, r.Bottom);
    }

    public const string KeyNames = "ASDJKL";
    static readonly ushort[] scans = {0x1E, 0x1F, 0x20, 0x24, 0x25, 0x26};
    public static bool Send(int lane, bool down)
    {
        var key = new Input { type = 1, scan = scans[lane], flags = down ? 8u : 10u };
        return SendInput(1, ref key, Marshal.SizeOf(typeof(Input))) == 1;
    }
}

sealed class Sizhu : Form
{
    readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer();
    readonly Stopwatch clock = Stopwatch.StartNew();
    readonly Label status, summary;
    readonly NumericUpDown lead;
    readonly Label[] keys = new Label[6];
    readonly bool[] pressed = new bool[6];
    readonly Color ink = Color.FromArgb(28, 59, 58), jade = Color.FromArgb(19, 108, 97);
    IntPtr target;
    Rectangle client;
    Bitmap image;
    Graphics capture;
    Timing timing;
    Vision vision;
    bool dry, ready, f7, f8;
    long started, lastVisible, lastDisplay;

    Label TextAt(string text, int x, int y, int w, int h, float size, bool bold = false)
    {
        var label = new Label { Text = text, AutoSize = false, TextAlign = ContentAlignment.MiddleLeft,
            ForeColor = ink, Bounds = new Rectangle(x,y,w,h),
            Font = new Font("Microsoft YaHei UI", size, bold ? FontStyle.Bold : FontStyle.Regular, GraphicsUnit.Pixel) };
        Controls.Add(label);
        return label;
    }

    Sizhu()
    {
        SuspendLayout();
        AutoScaleDimensions = new SizeF(96,96);
        AutoScaleMode = AutoScaleMode.Dpi;
        Text = "丝竹雅韵（改进版）  |  云·燕云十六声";
        BackColor = Color.FromArgb(245,247,244);
        StartPosition = FormStartPosition.CenterScreen;
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false;
        ClientSize = new Size(462, 347);
        TextAt("丝竹雅韵", 23, 14, 200, 44, 26, true);
        TextAt("单人六轨   /   云客户端", 283, 19, 170, 34, 14).ForeColor = jade;
        TextAt("看到六个键帽后，点击下方按钮或按快捷键切回游戏。", 24, 60, 420, 26, 15);
        foreach (bool preview in new[] { true, false })
        {
            var button = new Button { Text = preview ? "F7   只识别" : "F8   自动按键",
                Bounds = new Rectangle(preview ? 26 : 166, 94, 130, 36), TabStop = false,
                FlatStyle = FlatStyle.Flat, ForeColor = preview ? jade : Color.White,
                BackColor = preview ? Color.White : jade,
                Font = new Font("Microsoft YaHei UI", 15, FontStyle.Bold, GraphicsUnit.Pixel) };
            button.Click += delegate { if (target == IntPtr.Zero) Start(preview); };
            Controls.Add(button);
        }
        TextAt("F9   停止", 330, 94, 105, 36, 16, true).ForeColor = jade;
        for (int i = 0; i < 6; i++)
        {
            var key = TextAt(Desktop.KeyNames[i].ToString(), 26+i*70, 142, 60, 43, 19, true);
            key.TextAlign = ContentAlignment.MiddleCenter;
            key.BackColor = Color.White;
            keys[i] = key;
        }
        status = TextAt("待命，尚未发送按键", 24, 196, 425, 26, 15, true);
        summary = TextAt("切出游戏或按 Esc 也会停止。", 24, 222, 425, 24, 14);
        TextAt("提前量", 24, 259, 66, 28, 15);
        lead = new NumericUpDown { Minimum = 0, Maximum = 200, Value = 70, Increment = 10,
            Font = new Font("Microsoft YaHei UI", 15, GraphicsUnit.Pixel), Bounds = new Rectangle(89,259,76,30) };
        Controls.Add(lead);
        TextAt("毫秒     判定偏晚就增大，偏早就减小", 176, 259, 276, 28, 14);
        TextAt("官方将一键辅助宏列为违规，自动按键可能导致封号。", 24, 301, 426, 28, 14).ForeColor = Color.FromArgb(161,72,34);
        ResumeLayout();
        timer.Interval = 30;
        timer.Tick += Tick;
        timer.Start();
        FormClosing += delegate { timer.Stop(); Stop("已退出"); };
    }

    void Start(bool preview)
    {
        if (Array.IndexOf(pressed, true) >= 0) { Stop("请再次按快捷键启动"); return; }
        IntPtr window = Desktop.GetForegroundWindow();
        if (window == Handle)
        {
            if (!Desktop.FocusCloud()) { status.Text = "未切回游戏，请点游戏画面后再按 F7 或 F8"; return; }
            window = Desktop.GetForegroundWindow();
        }
        if (!Desktop.IsCloud(window)) { status.Text = "当前焦点不在云客户端，请点击游戏画面后重试"; return; }
        client = Desktop.Client(window);
        if (client.Width < 960 || client.Height < 540) { status.Text = "请将云客户端切到全屏后重试"; return; }
        target = window;
        dry = preview;
        ready = false;
        started = clock.ElapsedMilliseconds;
        timing = new Timing((int)lead.Value);
        vision = new Vision(client.Width, client.Height);
        image = new Bitmap(client.Width, client.Height - vision.StartRow, PixelFormat.Format32bppRgb);
        capture = Graphics.FromImage(image);
        lead.Enabled = false;
        timer.Interval = 10;
        status.Text = "正在寻找判定线下方的六个键帽…";
        summary.Text = "";
    }

    void Stop(string message)
    {
        string stuck = "";
        for (int i = 0; i < 6; i++)
        {
            if (pressed[i]) pressed[i] = !Desktop.Send(i, false);
            if (pressed[i]) stuck += Desktop.KeyNames[i] + " ";
            keys[i].BackColor = Color.White;
            keys[i].ForeColor = ink;
        }
        target = IntPtr.Zero;
        if (capture != null) { capture.Dispose(); capture = null; }
        if (image != null) { image.Dispose(); image = null; }
        vision = null;
        lead.Enabled = true;
        timer.Interval = 30;
        status.Text = stuck.Length == 0 ? message : "系统拒绝松键，请手动按一下并松开 " + stuck;
        if (timing != null) Stats();
    }

    void Stats()
    {
        int total = 0;
        foreach (int n in timing.Hits) total += n;
        summary.Text = (dry ? "试跑，未发按键" : "自动按键") + "    触发 " + total +
            " 次      各轨   " + string.Join("  /  ", timing.Hits);
    }

    void Tick(object sender, EventArgs e)
    {
        try
        {
            bool seven = Desktop.Pressed(Keys.F7), eight = Desktop.Pressed(Keys.F8);
            bool test = seven && !f7, play = eight && !f8;
            f7 = seven;
            f8 = eight;
            bool stop = Desktop.Pressed(Keys.F9) || Desktop.Pressed(Keys.Escape) ||
                Desktop.Pressed(Keys.Menu) || Desktop.Pressed(Keys.ControlKey) ||
                Desktop.Pressed(Keys.LWin) || Desktop.Pressed(Keys.RWin) || Desktop.Pressed(Keys.ShiftKey);
            if (target == IntPtr.Zero)
            {
                if (!stop && (test || play)) Start(test);
                return;
            }
            if (stop || Desktop.GetForegroundWindow() != target || Desktop.Client(target) != client)
            {
                Stop("已停止，按键已松开");
                return;
            }
            if (test || play)
            {
                bool change = dry != test;
                Stop("已停止，按键已松开");
                if (change) Start(test);
                return;
            }
            Frame();
        }
        catch (Exception error)
        {
            Stop("运行中断，已停止");
            summary.Text = error.Message;
            SystemSounds.Hand.Play();
        }
    }

    void Frame()
    {
        capture.CopyFromScreen(client.Left, client.Top + vision.StartRow, 0, 0, image.Size);
        long now = clock.ElapsedMilliseconds;
        vision.Read(image, vision.StartRow);
        if (!ready)
        {
            if (!vision.Align(image))
            {
                if (now - started > 6000)
                {
                    Stop("未找到六个键帽，请在单人演奏倒计时重试");
                    SystemSounds.Hand.Play();
                }
                return;
            }
            ready = true;
            status.Text = dry ? "识别中，未发送按键" : "自动按键中，按 F9 停止";
            SystemSounds.Asterisk.Play();
        }
        if (!vision.Visible())
        {
            if (now - lastVisible > 120) Stop("演奏界面已消失，已停止");
            return;
        }
        lastVisible = now;
        for (int i = 0; i < 6; i++)
        {
            var notes = vision.Scan(image, i, 560, Vision.Line + 50);
            bool active = timing.Step(i, now, notes, vision.Tail(image, i, timing.Trigger - 25));
            if (!dry && active != pressed[i])
            {
                if (Desktop.GetForegroundWindow() != target) { Stop("已切出游戏，已停止"); return; }
                if (!Desktop.Send(i, active)) { Stop("系统未接受按键，已停止"); return; }
                pressed[i] = active;
            }
            keys[i].BackColor = active ? jade : Color.White;
            keys[i].ForeColor = active ? Color.White : ink;
        }
        if (now - lastDisplay >= 180) { Stats(); lastDisplay = now; }
    }

    [STAThread]
    static void Main()
    {
        bool created;
        using (var single = new Mutex(false, "Local\\SizhuYayun_Cloud_Single", out created))
        {
            if (!created) { MessageBox.Show("丝竹雅韵已运行。请先退出当前版本，再打开改进版。"); return; }
            Desktop.SetProcessDPIAware();
            Application.EnableVisualStyles();
            using (var form = new Sizhu())
            {
                try { Application.Run(form); }
                finally { if (form.target != IntPtr.Zero) form.Stop("已停止"); }
            }
        }
    }
}
