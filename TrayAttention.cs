using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Windows.Forms;

// Only the tray thread owns the window, Shell registration, HICONs and badge.
internal sealed class TrayAttention : IDisposable
{
    private enum Status { Idle = 1, Shown, Foreground, NoTarget, NoForeground, Error }
    private enum Target { Absent, Present, Error }

    internal enum IconFrame { Idle, Bright, Dim }

    internal sealed class BadgeAnimation
    {
        private const uint FrameMilliseconds = 500;
        private readonly bool blink;
        private uint phaseAnchor;
        private bool dimPhase;

        internal BadgeAnimation(bool blink) { this.blink = blink; }

        internal int Mask { get; private set; }
        internal IconFrame Frame { get; private set; }

        internal void Reset()
        {
            Mask = 0;
            Frame = IconFrame.Idle;
            phaseAnchor = 0;
            dimPhase = false;
        }

        internal void Update(uint now, TaskbarAttention.ForegroundMatch foreground, int requestMask = 0)
        {
            if (foreground == TaskbarAttention.ForegroundMatch.Target)
            {
                Reset();
                return;
            }

            if (blink && Mask != 0)
            {
                // Keep the anchor close to the current tick. Counting whole
                // frames preserves the phase when ticks are delayed or wrap.
                uint frames = unchecked(now - phaseAnchor) / FrameMilliseconds;
                phaseAnchor = unchecked(phaseAnchor + frames * FrameMilliseconds);
                if ((frames & 1) != 0)
                    dimPhase = !dimPhase;
            }
            if (foreground == TaskbarAttention.ForegroundMatch.Unknown)
                return; // Advance logical time, but freeze the visible frame and ignore the request.

            if (requestMask != 0)
            {
                if (Mask == 0)
                    phaseAnchor = now;
                Mask |= requestMask;
            }
            Frame = Mask == 0 ? IconFrame.Idle : dimPhase ? IconFrame.Dim : IconFrame.Bright;
        }
    }

    internal sealed class PopupLifetime
    {
        private const uint VisibleMilliseconds = 4000;
        private uint latest;
        internal int Mask { get; private set; }

        internal void Accept(uint now, int mask)
        {
            Expire(now);
            Mask |= mask;
            latest = now;
        }

        internal void Expire(uint now)
        {
            if (Mask != 0 && unchecked(now - latest) >= VisibleMilliseconds)
                Reset();
        }

        internal void Reset()
        {
            Mask = 0;
            latest = 0;
        }
    }

    private const uint NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIF_MESSAGE = 1, NIF_ICON = 2, NIF_TIP = 4;
    private const uint TH32CS_SNAPPROCESS = 2, ERROR_NO_MORE_FILES = 18, TrayIconId = 1;
    private const int WM_TIMER = 0x113, WM_LBUTTONUP = 0x202;
    private const int WM_REQUEST = 0x8001, WM_STOP = 0x8002, WM_TRAY = 0x8003;
    private const int SM_CXSMICON = 49, SM_CYSMICON = 50;
    private const uint PollMilliseconds = 125, ScanMilliseconds = 1000, ClickCooldownMilliseconds = 750;
    private static readonly UIntPtr TimerId = new UIntPtr(1);
    private static readonly IntPtr InvalidHandle = new IntPtr(-1);

    internal static string CategoryText(int mask)
    {
        string text = (mask & 1) != 0 ? "收到审批请求" : "";
        if ((mask & 2) != 0)
            text += (text.Length == 0 ? "" : "、") + "收到提问";
        if ((mask & 4) != 0)
            text += (text.Length == 0 ? "" : "、") + "任务已结束";
        return text;
    }

    // Physical pixels under the tray thread's per-monitor DPI awareness.
    internal static Rectangle PopupBounds(Rectangle workArea, uint dpi)
    {
        if (workArea.Width <= 0 || workArea.Height <= 0)
            return Rectangle.Empty;
        double scale = dpi == 0 ? 1 : dpi / 96.0;
        int margin = (int)Math.Round(12 * scale);
        int insetX = Math.Min(margin, (workArea.Width - 1) / 2);
        int insetY = Math.Min(margin, (workArea.Height - 1) / 2);
        int width = Math.Min((int)Math.Round(252 * scale), workArea.Width - 2 * insetX);
        int height = Math.Min((int)Math.Round(54 * scale), workArea.Height - 2 * insetY);
        return new Rectangle(workArea.Right - insetX - width, workArea.Bottom - insetY - height, width, height);
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct NOTIFYICONDATA
    {
        internal uint Size;
        internal IntPtr Window;
        internal uint Id, Flags, CallbackMessage;
        internal IntPtr Icon;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Tip;
        internal uint State, StateMask;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] internal string Info;
        internal uint Version;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] internal string InfoTitle;
        internal uint InfoFlags;
        internal Guid GuidItem;
        internal IntPtr BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct PROCESSENTRY32
    {
        internal uint Size, Usage, Pid;
        internal UIntPtr DefaultHeapId;
        internal uint ModuleId, Threads, ParentPid;
        internal int PriorityClassBase;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] internal string ExeFile;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MSG
    {
        internal IntPtr Window;
        internal uint Message;
        internal IntPtr WParam, LParam;
        internal uint Time;
        internal int X, Y;
        internal uint Private;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFO
    {
        internal uint Size;
        internal IntPtr Reserved, Desktop, Title;
        internal uint X, Y, XSize, YSize, XCountChars, YCountChars, FillAttribute, Flags;
        internal ushort ShowWindow, ReservedByteCount;
        internal IntPtr ReservedBytes, StdInput, StdOutput, StdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        internal IntPtr Process, Thread;
        internal uint ProcessId, ThreadId;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool CreateProcessW(string application, [In, Out] StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags,
        IntPtr environment, string currentDirectory, ref STARTUPINFO startup, out PROCESS_INFORMATION process);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool Shell_NotifyIconW(uint message, ref NOTIFYICONDATA data);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint RegisterWindowMessageW(string name);

    [DllImport("user32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern IntPtr FindWindowW(string className, string windowName);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr SendMessageW(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern int GetMessageW(out MSG message, IntPtr window, uint min, uint max);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern IntPtr DispatchMessageW(ref MSG message);

    [DllImport("user32.dll")]
    private static extern void PostQuitMessage(int exitCode);

    [DllImport("user32.dll")]
    private static extern UIntPtr SetTimer(IntPtr window, UIntPtr id, uint interval, IntPtr callback);

    [DllImport("user32.dll")]
    private static extern bool KillTimer(IntPtr window, UIntPtr id);

    [DllImport("user32.dll")]
    private static extern IntPtr SetThreadDpiAwarenessContext(IntPtr context);

    [DllImport("user32.dll")]
    private static extern uint GetDpiForWindow(IntPtr window);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32FirstW(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern bool Process32NextW(IntPtr snapshot, ref PROCESSENTRY32 entry);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    private readonly Thread thread;
    private IntPtr window;
    private Status startup = Status.Error;

    private TrayAttention(string path, uint session, bool blink)
    {
        using (ManualResetEvent ready = new ManualResetEvent(false))
        {
            thread = new Thread(delegate() { Run(path, session, blink, ready); });
            thread.IsBackground = true;
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            ready.WaitOne();
        }
    }

    internal static TrayAttention TryStart(string path, uint session, bool blink)
    {
        try
        {
            // Desktop starts its Host as an Electron Node-mode child. Keep
            // that inherited flag out of a Desktop activation launched here.
            Environment.SetEnvironmentVariable("ELECTRON_RUN_AS_NODE", null);
            return new TrayAttention(path, session, blink);
        }
        catch (Exception) { return null; }
    }

    internal static bool IsOpenClick(IntPtr icon, IntPtr input, uint now, uint? lastClick)
    {
        // We use the default Shell callback format: wParam is the icon ID,
        // lParam is the mouse message (not a packed NOTIFYICON_VERSION_4 value).
        return icon == new IntPtr(TrayIconId) && input == new IntPtr(WM_LBUTTONUP) &&
            (!lastClick.HasValue || unchecked(now - lastClick.Value) >= ClickCooldownMilliseconds);
    }

    private static void RequestDesktopActivation(string path)
    {
        STARTUPINFO startup = new STARTUPINFO();
        startup.Size = (uint)Marshal.SizeOf(typeof(STARTUPINFO));
        PROCESS_INFORMATION process;
        // Desktop's single-instance handler restores the existing window. Do
        // not search PATH, pass arguments or share the helper's protocol pipes.
        StringBuilder commandLine = new StringBuilder("\"" + path + "\""); // argv[0] only.
        if (CreateProcessW(path, commandLine, IntPtr.Zero, IntPtr.Zero, false, 0,
            IntPtr.Zero, Path.GetDirectoryName(path), ref startup, out process))
        {
            CloseHandle(process.Thread);
            CloseHandle(process.Process);
        }
    }

    internal string StartupStatus { get { return StatusText(startup); } }

    internal string Request(int mask)
    {
        try
        {
            if (window != IntPtr.Zero && thread.IsAlive)
                return StatusText((Status)SendMessageW(window, WM_REQUEST, new IntPtr(mask), IntPtr.Zero).ToInt32());
        }
        catch (Exception) { }
        return "tray-error";
    }

    public void Dispose()
    {
        if (window != IntPtr.Zero && thread.IsAlive)
            SendMessageW(window, WM_STOP, IntPtr.Zero, IntPtr.Zero);
        thread.Join();
    }

    private static string StatusText(Status status)
    {
        switch (status)
        {
            case Status.Idle: return "idle";
            case Status.Shown: return "shown";
            case Status.Foreground: return "foreground";
            case Status.NoTarget: return "no-target";
            case Status.NoForeground: return "no-foreground";
            default: return "tray-error";
        }
    }

    private void Run(string path, uint session, bool blink, ManualResetEvent ready)
    {
        TrayWindow owner = null;
        bool signaled = false;
        try
        {
            if (!Environment.UserInteractive || session == 0)
                return;
            try { SetThreadDpiAwarenessContext(new IntPtr(-4)); } // PER_MONITOR_AWARE_V2
            catch (EntryPointNotFoundException) { }
            owner = new TrayWindow(path, session, blink);
            if (!owner.Open())
                return;
            startup = owner.Startup();
            window = owner.Handle;
            ready.Set();
            signaled = true;

            MSG message;
            while (GetMessageW(out message, IntPtr.Zero, 0, 0) > 0)
                DispatchMessageW(ref message);
        }
        catch (Exception) { } // Tray failure must not break the stdin/taskbar worker.
        finally
        {
            if (owner != null)
            {
                try { owner.Close(); }
                catch (Exception) { }
            }
            if (!signaled)
                ready.Set();
        }
    }

    private sealed class NoticeWindow : Form
    {
        private const int WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80;
        private const int WS_EX_LAYERED = 0x80000, WS_EX_NOACTIVATE = 0x08000000;
        private const int WM_NCHITTEST = 0x84, WM_MOUSEACTIVATE = 0x21;
        private const int HTTRANSPARENT = -1, MA_NOACTIVATE = 3;
        private const uint SWP_NOACTIVATE = 0x10, SWP_NOOWNERZORDER = 0x0200, LWA_ALPHA = 2;
        private static readonly IntPtr Topmost = new IntPtr(-1);

        [StructLayout(LayoutKind.Sequential)]
        private struct MonitorInfo
        {
            internal uint Size;
            internal int Left, Top, Right, Bottom, WorkLeft, WorkTop, WorkRight, WorkBottom;
            internal uint Flags;
        }

        [DllImport("user32.dll")]
        private static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfo info);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr window, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);

        [DllImport("user32.dll")]
        private static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);

        private string categoryText = "";
        private uint drawingDpi;

        internal NoticeWindow()
        {
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            DoubleBuffered = true;
        }

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams settings = base.CreateParams;
                // Layered + transparent passes mouse input to underlying windows
                // on other threads/processes, not just our STA thread.
                settings.ExStyle |= WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW | WS_EX_LAYERED | WS_EX_TRANSPARENT;
                return settings;
            }
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == WM_NCHITTEST)
                message.Result = new IntPtr(HTTRANSPARENT);
            else if (message.Msg == WM_MOUSEACTIVATE)
                message.Result = new IntPtr(MA_NOACTIVATE);
            else
                base.WndProc(ref message);
        }

        internal bool Place(IntPtr shellWindow, int mask, bool allowShow)
        {
            if (!Visible && !allowShow)
                return false; // Repositioning must never resurrect a notice.

            IntPtr monitor = MonitorFromWindow(shellWindow, 0); // Do not fall back to a different monitor.
            MonitorInfo info = new MonitorInfo();
            info.Size = (uint)Marshal.SizeOf(typeof(MonitorInfo));
            if (monitor == IntPtr.Zero || !GetMonitorInfoW(monitor, ref info))
                return false;

            uint dpi = 96;
            try { dpi = GetDpiForWindow(shellWindow); }
            catch (EntryPointNotFoundException) { }
            if (dpi == 0)
                dpi = 96;
            Rectangle bounds = PopupBounds(Rectangle.FromLTRB(info.WorkLeft, info.WorkTop, info.WorkRight, info.WorkBottom), dpi);
            if (bounds.IsEmpty || bounds.Width < 2 || bounds.Height < 2)
                return false;

            if (!Visible && !SetLayeredWindowAttributes(Handle, 0, 255, LWA_ALPHA))
                return false; // Do not show without an initialized layered window.
            if ((!Visible || bounds != Bounds) && !SetWindowPos(Handle, Topmost, bounds.X, bounds.Y,
                bounds.Width, bounds.Height, SWP_NOACTIVATE | SWP_NOOWNERZORDER))
                return false;

            string text = CategoryText(mask);
            if (text != categoryText || dpi != drawingDpi)
            {
                categoryText = text;
                drawingDpi = dpi;
                Invalidate();
            }
            if (!Visible)
                Show(); // ShowWithoutActivation uses SW_SHOWNOACTIVATE.
            return Visible;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            try
            {
                float scale = drawingDpi == 0 ? 1 : drawingDpi / 96f;
                float width = ClientSize.Width / scale, height = ClientSize.Height / scale;
                Graphics graphics = e.Graphics;
                graphics.Clear(Color.FromArgb(36, 36, 36));
                graphics.ScaleTransform(scale, scale);
                using (Pen rim = new Pen(Color.FromArgb(80, 80, 80)))
                using (Font systemFont = SystemFonts.MessageBoxFont)
                using (FontFamily fontFamily = systemFont.FontFamily)
                using (Font title = new Font(fontFamily, 14, FontStyle.Bold, GraphicsUnit.Pixel))
                using (Font message = new Font(fontFamily, 13, FontStyle.Regular, GraphicsUnit.Pixel))
                using (StringFormat textFormat = new StringFormat(StringFormatFlags.NoWrap)
                    { Trimming = StringTrimming.EllipsisCharacter })
                {
                    const float inset = 10, titleTop = 6, messageTop = 25, bottomInset = 5;
                    if (width >= 2 && height >= 2)
                        graphics.DrawRectangle(rim, 0.5f, 0.5f, width - 1, height - 1);
                    float textWidth = width - 2 * inset;
                    if (textWidth <= 0 || height <= messageTop + bottomInset)
                        return;
                    graphics.DrawString("DSH 提醒", title, Brushes.White,
                        new RectangleF(inset, titleTop, textWidth, messageTop - titleTop), textFormat);
                    graphics.DrawString(categoryText, message, Brushes.White,
                        new RectangleF(inset, messageTop, textWidth, height - messageTop - bottomInset), textFormat);
                }
            }
            catch (Exception)
            {
                // Fail closed without affecting the badge or invoking a WinForms error dialog.
                try { Hide(); }
                catch (Exception) { }
            }
        }
    }

    private sealed class TrayWindow : NativeWindow
    {
        private readonly string path, fileName;
        private readonly uint session;
        private readonly bool blink;
        private readonly BadgeAnimation badge;
        private readonly PopupLifetime popup = new PopupLifetime();
        private readonly StringBuilder image = new StringBuilder(32768);
        private NoticeWindow notice;
        private IntPtr noticeShell;
        private uint taskbarCreated, lastScan, shellPid, noticeShellPid;
        private uint? lastClick;
        private Target target;
        private int publishedMask, pixelWidth, pixelHeight;
        private IconFrame publishedFrame;
        private IntPtr shell, idleIcon, brightIcon, dimIcon;
        private bool registered, refreshRegistration, timer, stopping;

        internal TrayWindow(string path, uint session, bool blink)
        {
            this.path = path;
            this.session = session;
            this.blink = blink;
            badge = new BadgeAnimation(blink);
            fileName = Path.GetFileName(path);
        }

        internal bool Open()
        {
            taskbarCreated = RegisterWindowMessageW("TaskbarCreated");
            if (taskbarCreated == 0)
                return false;
            // A hidden top-level window (not HWND_MESSAGE) receives the broadcast.
            CreateParams settings = new CreateParams();
            settings.Style = unchecked((int)0x80000000); // WS_POPUP, without WS_VISIBLE
            settings.ExStyle = 0x08000080; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            CreateHandle(settings);
            timer = SetTimer(Handle, TimerId, PollMilliseconds, IntPtr.Zero) != UIntPtr.Zero;
            return timer;
        }

        internal Status Startup()
        {
            try
            {
                RefreshTarget();
                if (target == Target.Absent)
                    return Status.NoTarget;
                return target == Target.Present && Publish(0, IconFrame.Idle) ? Status.Idle : Status.Error;
            }
            catch (Exception) { return Status.Error; }
        }

        protected override void WndProc(ref Message message)
        {
            try
            {
                if (message.Msg == WM_REQUEST)
                {
                    int mask = message.WParam.ToInt32();
                    message.Result = new IntPtr((int)(mask >= 1 && mask <= 7 ? Apply(mask) : Status.Error));
                }
                else if (message.Msg == WM_STOP)
                {
                    stopping = true;
                    ClearPopup();
                    PostQuitMessage(0);
                }
                else if (message.Msg == WM_TRAY)
                    HandleTrayClick(message.WParam, message.LParam);
                else if (message.Msg == WM_TIMER && message.WParam == new IntPtr(1))
                    Tick();
                else if (taskbarCreated != 0 && message.Msg == (int)taskbarCreated)
                {
                    refreshRegistration = true;
                    RefreshTarget();
                    Tick();
                }
                else
                    base.WndProc(ref message);
            }
            catch (Exception)
            {
                if (message.Msg == WM_REQUEST)
                    message.Result = new IntPtr((int)Status.Error);
            }
        }

        private void HandleTrayClick(IntPtr icon, IntPtr input)
        {
            uint now = unchecked((uint)Environment.TickCount);
            if (stopping || !registered || !IsOpenClick(icon, input, now, lastClick))
                return;

            lastClick = now;
            if (!FindShell() || refreshRegistration)
                return;
            RefreshTarget();
            if (target == Target.Present)
                RequestDesktopActivation(path);
        }

        private Status Apply(int mask)
        {
            RefreshTarget();
            if (target == Target.Absent)
            {
                Remove();
                return Status.NoTarget;
            }
            if (target == Target.Error)
                return Status.Error;

            TaskbarAttention.ForegroundMatch front = TaskbarAttention.ReadTrayForeground(path, session, image);
            bool hadBadge = badge.Mask != 0 || (registered && publishedMask != 0);
            uint now = unchecked((uint)Environment.TickCount);
            badge.Update(now, front, mask);
            if (front == TaskbarAttention.ForegroundMatch.Unknown)
                return Status.NoForeground;
            if (front == TaskbarAttention.ForegroundMatch.Target)
                ClearPopup();

            bool published = Publish(badge.Mask, badge.Frame, true);
            if (front == TaskbarAttention.ForegroundMatch.Target)
            {
                if (hadBadge && !published)
                    Remove(); // Don't leave a stale badge if its tooltip/icon cannot be updated.
                return hadBadge && !published ? Status.Error : Status.Foreground;
            }
            if (published)
                AcceptPopup(now, mask);
            return published ? Status.Shown : Status.Error;
        }

        private void AcceptPopup(uint now, int mask)
        {
            try
            {
                if (stopping || !registered || shell == IntPtr.Zero)
                    return;
                if (noticeShell != shell || noticeShellPid != shellPid || notice == null || !notice.Visible)
                    ClearPopup();

                popup.Accept(now, mask);
                popup.Expire(unchecked((uint)Environment.TickCount));
                if (popup.Mask == 0)
                {
                    ClearPopup();
                    return;
                }
                noticeShell = shell;
                noticeShellPid = shellPid;
                if (notice == null)
                    notice = new NoticeWindow();
                if (!notice.Place(shell, popup.Mask, true))
                    ClearPopup();
            }
            catch (Exception) { ClearPopup(); } // A popup must never affect delivery status or the tray.
        }

        private void TickPopup(uint now)
        {
            if (popup.Mask == 0)
                return;
            try
            {
                popup.Expire(now);
                if (popup.Mask == 0 || !FindShell() || shell != noticeShell || shellPid != noticeShellPid ||
                    notice == null || !notice.Place(shell, popup.Mask, false))
                    ClearPopup();
            }
            catch (Exception) { ClearPopup(); }
        }

        private void ClearPopup()
        {
            popup.Reset();
            noticeShell = IntPtr.Zero;
            noticeShellPid = 0;
            if (notice != null)
            {
                try { notice.Hide(); }
                catch (Exception) { DisposePopup(); }
            }
        }

        private void DisposePopup()
        {
            NoticeWindow window = notice;
            notice = null;
            if (window != null)
            {
                try { window.Dispose(); }
                catch (Exception) { }
            }
        }

        private void Tick()
        {
            uint now = unchecked((uint)Environment.TickCount);
            TickPopup(now); // Expire notices even if the target/foreground is currently unknown.
            if (unchecked(now - lastScan) >= ScanMilliseconds)
                RefreshTarget();
            if (target == Target.Absent)
            {
                Remove();
                return;
            }
            if (target == Target.Error)
            {
                badge.Update(unchecked((uint)Environment.TickCount), TaskbarAttention.ForegroundMatch.Unknown);
                return;
            }

            if (badge.Mask != 0)
            {
                TaskbarAttention.ForegroundMatch front = TaskbarAttention.ReadTrayForeground(path, session, image);
                badge.Update(unchecked((uint)Environment.TickCount), front);
                if (front == TaskbarAttention.ForegroundMatch.Target)
                    ClearPopup();
                if (front == TaskbarAttention.ForegroundMatch.Unknown)
                {
                    // Refresh the Shell or DPI if needed, but keep exactly the
                    // last published badge and frame, even after a failed update.
                    Publish(publishedMask, publishedFrame);
                    return;
                }
            }
            if (!Publish(badge.Mask, badge.Frame) && badge.Mask == 0 && registered && publishedMask != 0)
                Remove();
        }

        private void RefreshTarget()
        {
            lastScan = unchecked((uint)Environment.TickCount);
            target = FindTarget();
            if (target == Target.Absent)
            {
                badge.Reset();
                ClearPopup();
            }
        }

        private Target FindTarget()
        {
            IntPtr snapshot = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
            if (snapshot == InvalidHandle)
                return Target.Error;
            try
            {
                PROCESSENTRY32 entry = new PROCESSENTRY32();
                entry.Size = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (!Process32FirstW(snapshot, ref entry))
                    return Target.Error;
                bool uncertain = false;
                do
                {
                    // A basename match is only a prefilter. The full path, current
                    // session and process liveness all have to be verified.
                    if (!string.Equals(entry.ExeFile, fileName, StringComparison.OrdinalIgnoreCase))
                        continue;
                    long created;
                    TaskbarAttention.ProcessMatch match = TaskbarAttention.ReadProcess(entry.Pid, path, session, image, out created);
                    if (match == TaskbarAttention.ProcessMatch.Target)
                        return Target.Present;
                    if (match == TaskbarAttention.ProcessMatch.Unknown)
                        uncertain = true;
                }
                while (Process32NextW(snapshot, ref entry));
                return !uncertain && Marshal.GetLastWin32Error() == ERROR_NO_MORE_FILES ? Target.Absent : Target.Error;
            }
            finally { CloseHandle(snapshot); }
        }

        private bool FindShell()
        {
            IntPtr currentShell = FindWindowW("Shell_TrayWnd", null);
            uint pid, currentSession;
            if (currentShell == IntPtr.Zero || GetWindowThreadProcessId(currentShell, out pid) == 0 ||
                !TaskbarAttention.ProcessIdToSessionId(pid, out currentSession) || currentSession != session)
            {
                refreshRegistration = true;
                return false;
            }
            if (currentShell != shell || pid != shellPid)
            {
                if (pid != shellPid)
                    registered = false;
                refreshRegistration = true;
                shell = currentShell;
                shellPid = pid;
            }
            return true;
        }

        private bool Publish(int mask, IconFrame frame, bool confirmRegistration = false)
        {
            if (!FindShell())
                return false;

            int width, height;
            SmallIconSize(shell, out width, out height);
            if (width != pixelWidth || height != pixelHeight)
            {
                ReplaceIcons(width, height);
                refreshRegistration = true;
            }
            if (frame == IconFrame.Dim && dimIcon == IntPtr.Zero)
                frame = IconFrame.Bright;

            bool sameRegistrationAndSummary = registered && !refreshRegistration && publishedMask == mask;
            if (sameRegistrationAndSummary && publishedFrame == frame && !confirmRegistration)
                return true;

            NOTIFYICONDATA data = IconData();
            data.Flags = NIF_ICON;
            data.Icon = frame == IconFrame.Idle ? idleIcon : frame == IconFrame.Dim ? dimIcon : brightIcon;
            if (sameRegistrationAndSummary && publishedFrame != frame)
            {
                if (Shell_NotifyIconW(NIM_MODIFY, ref data))
                {
                    publishedFrame = frame;
                    return true;
                }
                // Only recover with a full publish if the icon update failed.
                refreshRegistration = true;
            }

            data.Flags |= NIF_MESSAGE | NIF_TIP;
            data.CallbackMessage = WM_TRAY;
            data.Tip = Tooltip(mask);
            // TaskbarCreated can also mean a DPI change with the icon intact.
            // Try the expected operation first, then recover if the icon's gone
            // or if the Shell still recognizes the helper's HWND/UID.
            if (!Shell_NotifyIconW(registered ? NIM_MODIFY : NIM_ADD, ref data) &&
                !Shell_NotifyIconW(registered ? NIM_ADD : NIM_MODIFY, ref data))
            {
                refreshRegistration = true;
                return false;
            }

            refreshRegistration = false;
            registered = true;
            publishedMask = mask;
            publishedFrame = frame;
            return true;
        }

        private NOTIFYICONDATA IconData()
        {
            NOTIFYICONDATA data = new NOTIFYICONDATA();
            data.Size = (uint)Marshal.SizeOf(typeof(NOTIFYICONDATA));
            data.Window = Handle;
            data.Id = TrayIconId; // Local to this helper's HWND, not the official tray icon.
            return data;
        }

        private void Remove()
        {
            ClearPopup();
            if (registered)
            {
                if (!FindShell())
                    return;
                if (registered) // The registered Shell may have exited.
                {
                    NOTIFYICONDATA data = IconData();
                    if (!Shell_NotifyIconW(NIM_DELETE, ref data))
                        return;
                }
            }
            registered = false;
            publishedMask = 0;
            publishedFrame = IconFrame.Idle;
        }

        internal void Close()
        {
            badge.Reset();
            ClearPopup();
            DisposePopup();
            try
            {
                if (timer)
                    KillTimer(Handle, TimerId);
                // Try deletion even if a TaskbarCreated broadcast marked the
                // registration uncertain just before the last successful ADD.
                if (Handle != IntPtr.Zero)
                {
                    NOTIFYICONDATA data = IconData();
                    Shell_NotifyIconW(NIM_DELETE, ref data);
                }
            }
            finally
            {
                ReleaseIcon(ref idleIcon);
                ReleaseIcon(ref brightIcon);
                ReleaseIcon(ref dimIcon);
                if (Handle != IntPtr.Zero)
                    DestroyHandle();
            }
        }

        private static string Tooltip(int mask)
        {
            return "DSH 提醒：" + (mask == 0 ? "暂无新提醒" : CategoryText(mask));
        }

        private static void SmallIconSize(IntPtr shellWindow, out int width, out int height)
        {
            try
            {
                uint dpi = GetDpiForWindow(shellWindow);
                if (dpi != 0)
                {
                    width = Math.Max(16, GetSystemMetricsForDpi(SM_CXSMICON, dpi));
                    height = Math.Max(16, GetSystemMetricsForDpi(SM_CYSMICON, dpi));
                    return;
                }
            }
            catch (EntryPointNotFoundException) { }
            width = Math.Max(16, GetSystemMetrics(SM_CXSMICON));
            height = Math.Max(16, GetSystemMetrics(SM_CYSMICON));
        }

        private static void ReleaseIcon(ref IntPtr icon)
        {
            if (icon != IntPtr.Zero)
            {
                DestroyIcon(icon);
                icon = IntPtr.Zero;
            }
        }

        private void ReplaceIcons(int width, int height)
        {
            IntPtr idle = IntPtr.Zero, bright = IntPtr.Zero, dim = IntPtr.Zero;
            try
            {
                idle = DrawIcon(width, height, IconFrame.Idle);
                bright = DrawIcon(width, height, IconFrame.Bright);
                if (idle == IntPtr.Zero || bright == IntPtr.Zero)
                    throw new InvalidOperationException("Could not create tray icons.");
                if (blink)
                {
                    try { dim = DrawIcon(width, height, IconFrame.Dim); }
                    catch (Exception) { } // Optional: a missing dim icon falls back to bright red.
                }
                ReleaseIcon(ref idleIcon);
                ReleaseIcon(ref brightIcon);
                ReleaseIcon(ref dimIcon);
                idleIcon = idle;
                brightIcon = bright;
                dimIcon = dim;
                pixelWidth = width;
                pixelHeight = height;
                idle = bright = dim = IntPtr.Zero;
            }
            finally
            {
                ReleaseIcon(ref idle);
                ReleaseIcon(ref bright);
                ReleaseIcon(ref dim);
            }
        }

        private static IntPtr DrawIcon(int width, int height, IconFrame frame)
        {
            bool bright = frame == IconFrame.Bright, dim = frame == IconFrame.Dim;
            Color backing = Color.FromArgb(18, 37, 63);
            using (Bitmap bitmap = new Bitmap(width, height, PixelFormat.Format32bppArgb))
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (Brush body = new SolidBrush(bright ? Color.FromArgb(255, 225, 68) : backing))
            using (Pen rim = new Pen(bright ? Color.FromArgb(164, 111, 14) : Color.FromArgb(96, 202, 235), 1.2f))
            using (Pen mark = new Pen(bright ? backing : dim ? Color.FromArgb(174, 209, 232) : Color.White, 1.3f))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.ScaleTransform(width / 16f, height / 16f);
                graphics.FillEllipse(body, 1, 1, 14, 14);
                graphics.DrawEllipse(rim, 1, 1, 14, 14);
                mark.StartCap = mark.EndCap = LineCap.Round;
                mark.LineJoin = LineJoin.Round;
                graphics.DrawLines(mark, new[] { new PointF(4.5f, 7), new PointF(8, 4.6f), new PointF(11.5f, 7) });
                graphics.DrawLines(mark, new[] { new PointF(4.5f, 10.6f), new PointF(8, 8.2f), new PointF(11.5f, 10.6f) });
                if (frame != IconFrame.Idle)
                {
                    using (Brush outline = new SolidBrush(backing))
                    using (Brush badgeDot = new SolidBrush(Color.FromArgb(255, 95, 105)))
                    {
                        graphics.FillEllipse(outline, 8, 8, 8, 8);
                        graphics.FillEllipse(badgeDot, 9, 9, 6.5f, 6.5f);
                        graphics.FillEllipse(Brushes.White, 11.4f, 11.4f, 1.7f, 1.7f);
                    }
                }
                graphics.Flush();
                return bitmap.GetHicon();
            }
        }
    }
}
