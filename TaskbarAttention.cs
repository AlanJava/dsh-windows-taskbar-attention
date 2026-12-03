using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

internal static class TaskbarAttention
{
    private const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, SYNCHRONIZE = 0x00100000;
    private const uint STILL_ACTIVE = 259, WAIT_TIMEOUT = 258;

    internal enum ProcessMatch { Unknown, Other, Target }
    internal enum ForegroundMatch { Unknown, Other, Target }
    private const uint GA_ROOT = 2, GA_ROOTOWNER = 3, GW_OWNER = 4;
    private const int GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    private const int WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    private const uint FLASHW_STOP = 0, FLASHW_TRAY = 2, FLASHW_TIMERNOFG = 12;

    private struct WindowIdentity
    {
        internal IntPtr Window;
        internal uint Pid, ThreadId;
        internal long Created;

        internal bool Matches(WindowIdentity other)
        {
            return Window == other.Window && Pid == other.Pid &&
                ThreadId == other.ThreadId && Created == other.Created;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct FLASHWINFO
    {
        internal uint cbSize;
        internal IntPtr hwnd;
        internal uint dwFlags, uCount, dwTimeout;
    }

    [return: MarshalAs(UnmanagedType.Bool)]
    private delegate bool EnumWindowsProc(IntPtr window, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr data);

    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr window);

    [DllImport("user32.dll")]
    private static extern IntPtr GetAncestor(IntPtr window, uint flags);

    [DllImport("user32.dll")]
    private static extern IntPtr GetWindow(IntPtr window, uint command);

    // GWL_EXSTYLE is a 32-bit value on both x86 and x64.
    [DllImport("user32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetWindowLongW(IntPtr window, int index);

    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr window, out uint pid);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    [DllImport("user32.dll")]
    private static extern bool FlashWindowEx(ref FLASHWINFO info);

    [DllImport("dwmapi.dll")]
    private static extern int DwmGetWindowAttribute(IntPtr window, int attribute,
        out uint value, uint size);

    [DllImport("kernel32.dll")]
    private static extern void SetLastError(uint error);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentProcessId();

    [DllImport("kernel32.dll")]
    internal static extern bool ProcessIdToSessionId(uint pid, out uint session);

    [DllImport("kernel32.dll")]
    private static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);

    [DllImport("kernel32.dll")]
    private static extern bool CloseHandle(IntPtr handle);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern bool QueryFullProcessImageNameW(IntPtr process, uint flags,
        StringBuilder image, ref uint size);

    [DllImport("kernel32.dll")]
    private static extern bool GetProcessTimes(IntPtr process, out long created,
        out long exited, out long kernel, out long user);

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint exitCode);

    [DllImport("kernel32.dll")]
    private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);

    private static string CanonicalPath(string path)
    {
        path = path.Replace('/', '\\');
        if (path.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
            path = @"\\" + path.Substring(8);
        else if (path.StartsWith(@"\\?\", StringComparison.Ordinal))
            path = path.Substring(4);

        if (path.Length >= 3 &&
            ((path[0] >= 'A' && path[0] <= 'Z') || (path[0] >= 'a' && path[0] <= 'z')) &&
            path[1] == ':' && path[2] == '\\' && path.IndexOf(':', 2) < 0)
            return Path.GetFullPath(path);

        if (path.StartsWith(@"\\", StringComparison.Ordinal) && path.IndexOf(':') < 0)
        {
            int serverEnd = path.IndexOf('\\', 2);
            if (serverEnd > 2 && serverEnd < path.Length - 1)
            {
                int shareEnd = path.IndexOf('\\', serverEnd + 1);
                if (shareEnd > serverEnd + 1)
                {
                    string server = path.Substring(2, serverEnd - 2);
                    string share = path.Substring(serverEnd + 1, shareEnd - serverEnd - 1);
                    if (server != "." && server != ".." && share != "." && share != "..")
                        return Path.GetFullPath(path);
                }
            }
        }

        return null;
    }

    private static bool IsTaskbarCandidate(IntPtr window)
    {
        if (!IsWindowVisible(window) || GetAncestor(window, GA_ROOT) != window ||
            GetWindow(window, GW_OWNER) != IntPtr.Zero)
            return false;

        SetLastError(0);
        int exStyle = GetWindowLongW(window, GWL_EXSTYLE);
        if (exStyle == 0 && Marshal.GetLastWin32Error() != 0)
            return false;

        // A normal unowned top-level window needn't have WS_EX_APPWINDOW. Even
        // if set, it does not override this helper's stricter safety exclusions.
        if ((exStyle & (WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0)
            return false;

        // Minimized windows retain WS_VISIBLE; cloaked virtual-desktop windows
        // may also retain it but must not be selected.
        uint cloaked;
        return DwmGetWindowAttribute(window, DWMWA_CLOAKED, out cloaked, 4) == 0 && cloaked == 0;
    }

    internal static ProcessMatch ReadProcess(uint pid, string expectedPath, uint session,
        StringBuilder image, out long created, bool confirmLiveness = true)
    {
        created = 0;
        uint processSession;
        if (pid == 0 || !ProcessIdToSessionId(pid, out processSession))
            return ProcessMatch.Unknown;
        if (processSession != session)
            return ProcessMatch.Other;

        uint access = PROCESS_QUERY_LIMITED_INFORMATION | (confirmLiveness ? SYNCHRONIZE : 0);
        IntPtr process = OpenProcess(access, false, pid);
        if (process == IntPtr.Zero)
            return ProcessMatch.Unknown;

        try
        {
            image.Length = 0;
            uint size = (uint)image.Capacity;
            if (!QueryFullProcessImageNameW(process, 0, image, ref size))
                return ProcessMatch.Unknown;

            string imagePath;
            try { imagePath = CanonicalPath(image.ToString()); }
            catch (ArgumentException) { return ProcessMatch.Unknown; }
            catch (NotSupportedException) { return ProcessMatch.Unknown; }
            catch (PathTooLongException) { return ProcessMatch.Unknown; }

            if (imagePath == null)
                return ProcessMatch.Unknown;
            bool target = string.Equals(imagePath, expectedPath, StringComparison.OrdinalIgnoreCase);
            if (!target && !confirmLiveness)
                return ProcessMatch.Other;

            long exited, kernel, user;
            uint exitCode;
            // A process may actually exit with code STILL_ACTIVE (259).
            if (!GetProcessTimes(process, out created, out exited, out kernel, out user) ||
                created == 0 || !GetExitCodeProcess(process, out exitCode) || exitCode != STILL_ACTIVE ||
                (confirmLiveness && WaitForSingleObject(process, 0) != WAIT_TIMEOUT))
                return ProcessMatch.Unknown;

            return target ? ProcessMatch.Target : ProcessMatch.Other;
        }
        finally
        {
            CloseHandle(process);
        }
    }

    private static bool ReadIdentity(IntPtr window, string expectedPath, uint session,
        StringBuilder image, out WindowIdentity identity)
    {
        uint pid, currentPid;
        long created;
        identity = new WindowIdentity();
        uint threadId = GetWindowThreadProcessId(window, out pid);
        // Preserve the original taskbar access rights; tray tracking separately
        // requests SYNCHRONIZE for a stronger liveness check.
        if (threadId == 0 || ReadProcess(pid, expectedPath, session, image, out created, false) != ProcessMatch.Target ||
            GetWindowThreadProcessId(window, out currentPid) != threadId || currentPid != pid)
            return false;

        identity.Window = window;
        identity.Pid = pid;
        identity.ThreadId = threadId;
        identity.Created = created;
        return true;
    }

    internal static ForegroundMatch ReadTrayForeground(string path, uint session, StringBuilder image)
    {
        IntPtr front = GetForegroundWindow();
        uint frontPid, currentPid;
        uint frontThread = GetWindowThreadProcessId(front, out frontPid);
        IntPtr root = frontThread == 0 ? IntPtr.Zero : GetAncestor(front, GA_ROOT);
        if (root == IntPtr.Zero)
            return ForegroundMatch.Unknown;

        bool uncertain = false;
        // Check the foreground window itself, its top-level root (if needed),
        // then the owner chain, including cross-process dialogs owned by DSH.
        IntPtr window = front;
        for (int depth = 0; depth < 32; depth++)
        {
            uint pid;
            long created;
            uint thread = GetWindowThreadProcessId(window, out pid);
            if (thread == 0)
                return ForegroundMatch.Unknown;
            ProcessMatch match = ReadProcess(pid, path, session, image, out created);
            if (GetWindowThreadProcessId(window, out currentPid) != thread || currentPid != pid)
                return ForegroundMatch.Unknown;
            if (match == ProcessMatch.Target || match == ProcessMatch.Unknown)
            {
                if (GetWindowThreadProcessId(front, out currentPid) != frontThread || currentPid != frontPid ||
                    GetForegroundWindow() != front)
                    return ForegroundMatch.Unknown;
                if (match == ProcessMatch.Target)
                    return ForegroundMatch.Target;
                uncertain = true;
            }

            IntPtr next = depth == 0 && front != root ? root : GetWindow(window, GW_OWNER);
            if (next == IntPtr.Zero)
                return uncertain || GetWindowThreadProcessId(front, out currentPid) != frontThread ||
                    currentPid != frontPid || GetForegroundWindow() != front
                    ? ForegroundMatch.Unknown : ForegroundMatch.Other;
            window = next;
        }
        return ForegroundMatch.Unknown;
    }

    private static string Request(string path, uint session,
        Dictionary<IntPtr, WindowIdentity> flashed)
    {
        // Reuse one buffer across enumeration; QueryFullProcessImageName uses
        // Win32 path format and accepts a buffer larger than MAX_PATH.
        StringBuilder image = new StringBuilder(32768);
        WindowIdentity target = new WindowIdentity();
        bool ambiguous = false;
        bool enumerationError = false;
        bool completed = EnumWindows(delegate(IntPtr window, IntPtr data)
        {
            // A managed exception must not unwind through the Win32 callback.
            try
            {
                WindowIdentity candidate;
                if (!IsTaskbarCandidate(window) ||
                    !ReadIdentity(window, path, session, image, out candidate))
                    return true;
                if (target.Window != IntPtr.Zero && target.Window != window)
                {
                    ambiguous = true;
                    return false;
                }
                target = candidate;
                return true;
            }
            catch (Exception)
            {
                enumerationError = true;
                return false;
            }
        }, IntPtr.Zero);

        if (ambiguous)
            return "ambiguous";
        if (!completed || enumerationError)
            return "error";

        WindowIdentity current;
        if (target.Window == IntPtr.Zero || !IsTaskbarCandidate(target.Window) ||
            !ReadIdentity(target.Window, path, session, image, out current) || !target.Matches(current))
            return "no-target";

        IntPtr front = GetForegroundWindow();
        if (front == IntPtr.Zero)
            return "no-foreground";
        if (front == target.Window)
            return "foreground";

        IntPtr rootOwner = GetAncestor(front, GA_ROOTOWNER);
        uint frontPid;
        if (rootOwner == IntPtr.Zero || GetWindowThreadProcessId(front, out frontPid) == 0 ||
            GetForegroundWindow() != front)
            return "no-foreground";
        if (rootOwner == target.Window || frontPid == target.Pid)
            return "foreground";

        if (flashed == null)
            return "available";

        ChangeFlash(target.Window, FLASHW_TRAY | FLASHW_TIMERNOFG);
        flashed[target.Window] = target;
        return "flashed";
    }

    private static void ChangeFlash(IntPtr window, uint flags)
    {
        FLASHWINFO info = new FLASHWINFO();
        info.cbSize = (uint)Marshal.SizeOf(typeof(FLASHWINFO));
        info.hwnd = window;
        info.dwFlags = flags;
        // A zero return means the caption was inactive before the call, not
        // that the request failed. FlashWindowEx neither activates nor restores.
        FlashWindowEx(ref info);
    }

    private static string SafeRequest(string path, uint session, Dictionary<IntPtr, WindowIdentity> flashed)
    {
        try { return Request(path, session, flashed); }
        catch (Exception) { return "error"; }
    }

    private static void StopFlashing(string path, uint session, Dictionary<IntPtr, WindowIdentity> flashed)
    {
        StringBuilder image = new StringBuilder(32768);
        foreach (WindowIdentity saved in flashed.Values)
        {
            try
            {
                WindowIdentity current;
                if (ReadIdentity(saved.Window, path, session, image, out current) && saved.Matches(current))
                    ChangeFlash(saved.Window, FLASHW_STOP);
            }
            catch (Exception)
            {
                // Best-effort cleanup; EOF must never emit another status line.
            }
        }
    }

    private static void Emit(string status)
    {
        Console.Out.WriteLine(status);
        Console.Out.Flush();
    }

    private static int Main(string[] args)
    {
        bool probe = args.Length == 2 && string.Equals(args[1], "--probe", StringComparison.Ordinal);
        bool blinkTray = args.Length == 2 && string.Equals(args[1], "--tray", StringComparison.Ordinal);
        bool enableTray = blinkTray || (args.Length == 2 && string.Equals(args[1], "--tray-static", StringComparison.Ordinal));
        string path = null;
        uint session = 0;
        try
        {
            if ((args.Length == 1 || probe || enableTray) && Environment.OSVersion.Platform == PlatformID.Win32NT)
                path = CanonicalPath(args[0]);
            if (path == null || !string.Equals(Path.GetExtension(path), ".exe", StringComparison.OrdinalIgnoreCase) ||
                !ProcessIdToSessionId(GetCurrentProcessId(), out session))
                path = null;
        }
        catch (Exception)
        {
            path = null;
        }

        if (path == null)
        {
            Emit("error");
            return 1;
        }

        if (probe)
        {
            string status = SafeRequest(path, session, null);
            Emit(status);
            return status == "error" ? 1 : 0;
        }

        Dictionary<IntPtr, WindowIdentity> flashed = new Dictionary<IntPtr, WindowIdentity>();
        TrayAttention tray = enableTray ? TrayAttention.TryStart(path, session, blinkTray) : null;
        try
        {
            Emit("ready " + (!enableTray ? "off" : tray == null ? "tray-error" : tray.StartupStatus));
            string line;
            const string command = "attention ";
            while ((line = Console.In.ReadLine()) != null)
            {
                if (line.Length != command.Length + 3 || !line.StartsWith(command, StringComparison.Ordinal) ||
                    line[command.Length] < '0' || line[command.Length] > '7' || line[command.Length + 1] != ' ' ||
                    (line[command.Length + 2] != '0' && line[command.Length + 2] != '1'))
                    continue;

                int mask = line[command.Length] - '0';
                string taskbarStatus = line[command.Length + 2] == '0' ? "off" : SafeRequest(path, session, flashed);
                string trayStatus = !enableTray || mask == 0 ? "off" : tray == null ? "tray-error" : tray.Request(mask);
                Emit("result " + taskbarStatus + " " + trayStatus);
            }
            return 0;
        }
        catch (IOException)
        {
            return 1;
        }
        finally
        {
            try
            {
                if (flashed.Count != 0)
                    StopFlashing(path, session, flashed);
            }
            finally
            {
                if (tray != null)
                    tray.Dispose();
            }
        }
    }
}
