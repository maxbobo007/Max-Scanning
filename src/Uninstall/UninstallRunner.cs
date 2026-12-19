using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace MaxScanning.Uninstall;

public sealed record UninstallResult(bool Started, bool Cancelled, bool Removed, int? ExitCode, TimeSpan Elapsed, string Command, string Error);

/// <summary>
/// Runs an app's own uninstaller and waits for it and every process it starts. Many uninstallers copy themselves to
/// %TEMP%, start the copy and exit at once (Inno Setup, NSIS), so waiting on the first process alone is not enough.
/// </summary>
public static class UninstallRunner
{
    static readonly Regex MsiInstall = new(@"msiexec(\.exe)?""?\s.*?/[IX]\s*(\{[0-9A-Fa-f\-]{36}\})", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    /// <summary>The program and arguments that remove the app. MSI products always go through msiexec /X (never /I, which opens repair).</summary>
    public static (string File, string Args) BuildCommand(InstalledApp a)
    {
        if (a.IsStore) return StoreApps.RemoveCommand(a);
        if (a.IsMsi && a.ProductCode.Length > 0) return ("msiexec.exe", "/X" + a.ProductCode);
        string cmd = Environment.ExpandEnvironmentVariables((a.UninstallString.Length > 0 ? a.UninstallString : a.QuietUninstallString).Trim());
        var m = MsiInstall.Match(cmd);
        if (m.Success) return ("msiexec.exe", "/X" + m.Groups[2].Value.ToUpperInvariant());
        return Split(cmd);
    }

    /// <summary>The uninstaller named in the registry no longer exists, so only a forced removal can clean the app up.</summary>
    public static bool UninstallerMissing(InstalledApp a)
    {
        if (a.IsStore || a.IsMsi) return false;
        var (file, _) = BuildCommand(a);
        if (file.Length == 0) return true;
        if (file.Contains("://")) return false;                       // steam://uninstall/..., protocol handlers
        if (!Path.IsPathRooted(file)) return false;                   // resolved through PATH (rundll32, cmd ...)
        return !File.Exists(file);
    }

    public static (string File, string Args) Split(string cmd)
    {
        if (cmd.Length == 0) return ("", "");
        if (cmd[0] == '"')
        {
            int end = cmd.IndexOf('"', 1);
            return end > 0 ? (cmd[1..end], cmd[(end + 1)..].Trim()) : (cmd.Trim('"'), "");
        }
        if (File.Exists(cmd)) return (cmd, "");
        int i = 0;
        while ((i = cmd.IndexOf(' ', i + 1)) > 0)
        {
            string head = cmd[..i];
            if (head.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(head)) return (head, cmd[i..].Trim());
        }
        int exe = cmd.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
        if (exe > 0 && (exe + 4 == cmd.Length || cmd[exe + 4] == ' ')) return (cmd[..(exe + 4)], cmd[(exe + 4)..].Trim());
        int sp = cmd.IndexOf(' ');
        return sp > 0 ? (cmd[..sp], cmd[(sp + 1)..].Trim()) : (cmd, "");
    }

    public static async Task<UninstallResult> RunAsync(InstalledApp app, IntPtr owner, CancellationToken ct)
    {
        var (file, args) = BuildCommand(app);
        string shown = args.Length > 0 ? $"\"{file}\" {args}" : $"\"{file}\"";
        var sw = System.Diagnostics.Stopwatch.StartNew();
        if (file.Length == 0) return new(false, false, false, null, sw.Elapsed, shown, "No uninstall command");

        var sei = new Native.SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<Native.SHELLEXECUTEINFO>(),
            fMask = SEE_MASK_NOCLOSEPROCESS | SEE_MASK_FLAG_NO_UI,
            hwnd = owner,
            lpFile = file,
            lpParameters = args,
            lpDirectory = Path.IsPathRooted(file) ? Path.GetDirectoryName(file) : null,
            nShow = app.IsStore ? 0 : 1,
        };
        if (!Native.ShellExecuteExW(ref sei))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == ERROR_CANCELLED) return new(false, true, false, null, sw.Elapsed, shown, "");   // UAC prompt declined
            return new(false, false, false, null, sw.Elapsed, shown, new Win32Exception(err).Message);
        }

        int? exit = null;
        if (sei.hProcess != IntPtr.Zero)
        {
            try
            {
                await Task.Run(() => WaitForTree(sei.hProcess, ct), ct);
                if (GetExitCodeProcess(sei.hProcess, out uint code)) exit = unchecked((int)code);
            }
            catch (OperationCanceledException) { }
            finally { CloseHandle(sei.hProcess); }
        }

        // Some uninstallers remove their registry key a moment after the last process exits.
        bool removed = false;
        int checks = app.IsStore ? 1 : 6;
        for (int i = 0; i < checks && !(removed = !await Task.Run(() => AppRegistry.StillInstalled(app))); i++)
        {
            if (ct.IsCancellationRequested) break;
            await Task.Delay(500, CancellationToken.None);
        }

        // Handed off: a launcher (Steam, Epic, Office Click-to-Run) or a quickly exiting stub does the real work later.
        // Keep watching the registry until the entry disappears, the user stops waiting, or five minutes pass.
        bool handedOff = sei.hProcess == IntPtr.Zero || sw.Elapsed < TimeSpan.FromSeconds(8);
        if (!removed && handedOff && !app.IsStore)
        {
            var until = DateTime.UtcNow + TimeSpan.FromMinutes(5);
            while (!ct.IsCancellationRequested && DateTime.UtcNow < until)
            {
                try { await Task.Delay(1000, ct); } catch (OperationCanceledException) { break; }
                if (removed = !AppRegistry.StillInstalled(app)) break;
            }
        }
        return new(true, false, removed, exit, sw.Elapsed, shown, "");
    }

    /// <summary>Wait until the started process and all its descendants have exited (Toolhelp snapshot polling).</summary>
    static void WaitForTree(IntPtr hRoot, CancellationToken ct)
    {
        int rootPid = (int)GetProcessId(hRoot);
        var tracked = new HashSet<int> { rootPid };
        bool rootGone = false;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            bool rootAlive = WaitForSingleObject(hRoot, 0) == WAIT_TIMEOUT;
            var procs = Snapshot();
            // adopt children of anything tracked (repeat so a whole chain started since the last poll is caught)
            for (bool grew = true; grew;)
            {
                grew = false;
                foreach (var (pid, p) in procs)
                    if (pid != p.Parent && tracked.Contains(p.Parent) && tracked.Add(pid)) grew = true;
            }
            // once the root is gone its PID can be reused by an unrelated process: stop adopting through it
            if (!rootAlive && !rootGone) { rootGone = true; tracked.Remove(rootPid); }
            // forget processes that are gone, so a reused PID can never keep us waiting
            tracked.RemoveWhere(p => p != rootPid && !procs.ContainsKey(p));
            // a "sorry to see you go" page opened in a browser is not part of the uninstall
            bool anyChild = tracked.Any(p => p != rootPid && !(rootGone && IsIgnorable(procs[p].Exe)));
            if (!rootAlive && !anyChild) return;
            ct.WaitHandle.WaitOne(250);
        }
    }

    static readonly HashSet<string> IgnorableExes = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "iexplore.exe", "opera.exe", "brave.exe", "vivaldi.exe",
        "explorer.exe", "conhost.exe", "notepad.exe", "WerFault.exe",
    };

    static bool IsIgnorable(string exe) => IgnorableExes.Contains(exe);

    static Dictionary<int, (int Parent, string Exe)> Snapshot()
    {
        var map = new Dictionary<int, (int, string)>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == Native.INVALID_HANDLE_VALUE) return map;
        try
        {
            var e = new PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<PROCESSENTRY32W>() };
            if (Process32FirstW(snap, ref e))
                do { map[(int)e.th32ProcessID] = ((int)e.th32ParentProcessID, e.szExeFile ?? ""); } while (Process32NextW(snap, ref e));
        }
        finally { CloseHandle(snap); }
        return map;
    }

    // ------------------------------------------------------------------ interop
    const uint SEE_MASK_NOCLOSEPROCESS = 0x40, SEE_MASK_FLAG_NO_UI = 0x400;
    const int ERROR_CANCELLED = 1223;
    const uint WAIT_TIMEOUT = 0x102, TH32CS_SNAPPROCESS = 0x2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct PROCESSENTRY32W
    {
        public uint dwSize, cntUsage, th32ProcessID;
        public UIntPtr th32DefaultHeapID;
        public uint th32ModuleID, cntThreads, th32ParentProcessID;
        public int pcPriClassBase;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)] public string szExeFile;
    }

    [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr CreateToolhelp32Snapshot(uint flags, uint pid);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool Process32FirstW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool Process32NextW(IntPtr snap, ref PROCESSENTRY32W e);
    [DllImport("kernel32.dll")] static extern uint GetProcessId(IntPtr h);
    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool GetExitCodeProcess(IntPtr h, out uint code);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
