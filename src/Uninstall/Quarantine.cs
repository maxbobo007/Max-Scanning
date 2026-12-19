using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32;

namespace MaxScanning.Uninstall;

public enum QuarantineStatus { Pending, Quarantined, Recycled, Missing, Denied, Failed, Restored }

public sealed class QuarantineItem
{
    public LeftoverKind Kind { get; set; }
    public string Original { get; set; } = "";
    public string ValueName { get; set; } = "";
    public bool Wow32 { get; set; }
    public long Bytes { get; set; }
    public string Stored { get; set; } = "";          // file name inside the session's "items" folder, or the .reg backup
    public QuarantineStatus Status { get; set; }
    public string Error { get; set; } = "";
    // registry value backup
    public RegistryValueKind ValueKind { get; set; }
    public string ValueText { get; set; }
    public string[] ValueMulti { get; set; }
    public long ValueNumber { get; set; }

    [JsonIgnore] public string Display => (Kind == LeftoverKind.RegistryValue ? Original + "  →  " + ValueName : Original) + (Wow32 ? "  (32-bit)" : "");
    [JsonIgnore] public bool IsRegistry => Kind is LeftoverKind.RegistryKey or LeftoverKind.RegistryValue;
}

public sealed class QuarantineSession
{
    public string App { get; set; } = "";
    public string Publisher { get; set; } = "";
    public DateTime Created { get; set; }
    public List<QuarantineItem> Items { get; set; } = new();
    [JsonIgnore] public string Dir { get; set; } = "";

    [JsonIgnore] public long Bytes => Items.Where(i => i.Status is QuarantineStatus.Quarantined or QuarantineStatus.Recycled).Sum(i => i.Bytes);
    [JsonIgnore] public int Held => Items.Count(i => i.Status == QuarantineStatus.Quarantined);
    [JsonIgnore] public int NeedAdmin => Items.Count(i => i.Status == QuarantineStatus.Denied);
}

/// <summary>
/// Undoable removal. Files and folders are moved into %LocalAppData%\MaxScanning\Quarantine\&lt;session&gt; (or the Recycle
/// Bin when they are on another drive); registry keys are exported with reg.exe before they are deleted, and registry
/// values are copied into the session manifest. Everything can be put back until the session is emptied.
/// </summary>
public static class Quarantine
{
    public static string Root =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "MaxScanning", "Quarantine");

    static readonly JsonSerializerOptions Json = new() { WriteIndented = true, Converters = { new JsonStringEnumConverter() } };
    const string Manifest = "session.json";

    public static QuarantineSession Create(InstalledApp app, IEnumerable<Leftover> items)
    {
        string safe = new string(app.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray()).Trim();
        if (safe.Length > 40) safe = safe[..40];
        string dir = Path.Combine(Root, DateTime.Now.ToString("yyyyMMdd-HHmmss") + " " + safe);
        while (Directory.Exists(dir)) dir += "_";
        Directory.CreateDirectory(Path.Combine(dir, "items"));
        var s = new QuarantineSession { App = app.Name, Publisher = app.Publisher, Created = DateTime.Now, Dir = dir };
        int n = 0;
        foreach (var l in items)
            s.Items.Add(new QuarantineItem
            {
                Kind = l.Kind, Original = l.Path, ValueName = l.ValueName, Wow32 = l.Wow32, Bytes = l.Bytes,
                Stored = $"{++n:D3}" + (l.Kind == LeftoverKind.RegistryKey ? ".reg" : l.IsRegistry ? "" : " " + SafeLeaf(l.Path)),
            });
        Save(s);
        return s;
    }

    static string SafeLeaf(string path)
    {
        string leaf = Path.GetFileName(path.TrimEnd('\\'));
        return leaf.Length > 60 ? leaf[..60] : leaf;
    }

    public static void Save(QuarantineSession s) => File.WriteAllText(Path.Combine(s.Dir, Manifest), JsonSerializer.Serialize(s, Json));

    public static QuarantineSession Load(string dir)
    {
        var s = JsonSerializer.Deserialize<QuarantineSession>(File.ReadAllText(Path.Combine(dir, Manifest)), Json);
        s.Dir = dir;
        return s;
    }

    public static List<QuarantineSession> List()
    {
        var list = new List<QuarantineSession>();
        if (!Directory.Exists(Root)) return list;
        foreach (var d in Directory.EnumerateDirectories(Root))
            try { if (File.Exists(Path.Combine(d, Manifest))) list.Add(Load(d)); } catch { }
        return list.OrderByDescending(s => s.Created).ToList();
    }

    // ------------------------------------------------------------------ remove
    /// <summary>Move every pending (or previously denied) item away. Items that need administrator rights end as Denied.</summary>
    public static void Apply(QuarantineSession s)
    {
        string itemsDir = Path.Combine(s.Dir, "items");
        Directory.CreateDirectory(itemsDir);
        foreach (var it in s.Items.Where(i => i.Status is QuarantineStatus.Pending or QuarantineStatus.Denied or QuarantineStatus.Failed))
        {
            try
            {
                it.Error = "";
                it.Status = it.Kind switch
                {
                    LeftoverKind.Folder or LeftoverKind.File => RemoveFileItem(it, itemsDir),
                    LeftoverKind.RegistryKey => RemoveKey(it, s.Dir),
                    _ => RemoveValue(it),
                };
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException) { it.Status = QuarantineStatus.Denied; it.Error = ex.Message; }
            catch (Exception ex) { it.Status = QuarantineStatus.Failed; it.Error = ex.Message; }
            Save(s);
        }
    }

    static QuarantineStatus RemoveFileItem(QuarantineItem it, string itemsDir)
    {
        bool dir = it.Kind == LeftoverKind.Folder;
        if (dir ? !Directory.Exists(it.Original) : !File.Exists(it.Original)) return QuarantineStatus.Missing;
        string dest = Path.Combine(itemsDir, it.Stored);
        if (SameVolume(it.Original, itemsDir))
        {
            if (dir) Directory.Move(it.Original, dest); else File.Move(it.Original, dest);
            return QuarantineStatus.Quarantined;
        }
        var opt = Microsoft.VisualBasic.FileIO.RecycleOption.SendToRecycleBin;
        var ui = Microsoft.VisualBasic.FileIO.UIOption.OnlyErrorDialogs;
        if (dir) Microsoft.VisualBasic.FileIO.FileSystem.DeleteDirectory(it.Original, ui, opt);
        else Microsoft.VisualBasic.FileIO.FileSystem.DeleteFile(it.Original, ui, opt);
        return QuarantineStatus.Recycled;
    }

    static bool SameVolume(string a, string b) =>
        string.Equals(Native.VolumeRoot(a), Native.VolumeRoot(b), StringComparison.OrdinalIgnoreCase);

    static QuarantineStatus RemoveKey(QuarantineItem it, string sessionDir)
    {
        var (hive, sub) = Split(it.Original);
        using var b = RegistryKey.OpenBaseKey(hive, View(it));
        using (var probe = b.OpenSubKey(sub))
            if (probe == null) return QuarantineStatus.Missing;
        string file = Path.Combine(sessionDir, it.Stored);
        int code = Reg($"export \"{it.Original}\" \"{file}\" /y {RegView(it)}");
        if (code != 0 || !File.Exists(file)) throw new IOException($"reg export failed ({code})");
        b.DeleteSubKeyTree(sub, false);
        return QuarantineStatus.Quarantined;
    }

    static QuarantineStatus RemoveValue(QuarantineItem it)
    {
        var (hive, sub) = Split(it.Original);
        using var b = RegistryKey.OpenBaseKey(hive, View(it));
        using var k = b.OpenSubKey(sub, true);
        if (k == null || k.GetValue(it.ValueName, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is not { } v) return QuarantineStatus.Missing;
        it.ValueKind = k.GetValueKind(it.ValueName);
        switch (v)
        {
            case string str: it.ValueText = str; break;
            case string[] multi: it.ValueMulti = multi; break;
            case byte[] bytes: it.ValueText = Convert.ToBase64String(bytes); break;
            case int i: it.ValueNumber = (uint)i; break;
            case long l: it.ValueNumber = l; break;
        }
        k.DeleteValue(it.ValueName, false);
        return QuarantineStatus.Quarantined;
    }

    // ------------------------------------------------------------------ restore / purge
    public static void Restore(QuarantineSession s)
    {
        string itemsDir = Path.Combine(s.Dir, "items");
        foreach (var it in s.Items.Where(i => i.Status == QuarantineStatus.Quarantined))
        {
            try
            {
                it.Error = "";
                switch (it.Kind)
                {
                    case LeftoverKind.Folder or LeftoverKind.File:
                        string src = Path.Combine(itemsDir, it.Stored);
                        if (Directory.Exists(it.Original) || File.Exists(it.Original)) throw new IOException("Something already exists at the original path");
                        Directory.CreateDirectory(Path.GetDirectoryName(it.Original)!);
                        if (it.Kind == LeftoverKind.Folder) Directory.Move(src, it.Original); else File.Move(src, it.Original);
                        break;
                    case LeftoverKind.RegistryKey:
                        int code = Reg($"import \"{Path.Combine(s.Dir, it.Stored)}\" {RegView(it)}");
                        if (code != 0) throw new UnauthorizedAccessException($"reg import failed ({code})");
                        break;
                    default:
                        var (hive, sub) = Split(it.Original);
                        using (var b = RegistryKey.OpenBaseKey(hive, View(it)))
                        using (var k = b.CreateSubKey(sub, true))
                        {
                            object data = it.ValueKind switch
                            {
                                RegistryValueKind.MultiString => it.ValueMulti ?? Array.Empty<string>(),
                                RegistryValueKind.Binary => Convert.FromBase64String(it.ValueText ?? ""),
                                RegistryValueKind.DWord => unchecked((int)(uint)it.ValueNumber),
                                RegistryValueKind.QWord => it.ValueNumber,
                                _ => it.ValueText ?? "",
                            };
                            k.SetValue(it.ValueName, data, it.ValueKind);
                        }
                        break;
                }
                it.Status = QuarantineStatus.Restored;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or SecurityException) { it.Error = "denied: " + ex.Message; }
            catch (Exception ex) { it.Error = ex.Message; }
            Save(s);
        }
        if (s.Items.All(i => i.Status != QuarantineStatus.Quarantined)) TryDeleteDir(s.Dir);
    }

    /// <summary>Restore stopped on items only an administrator can put back.</summary>
    public static bool RestoreNeedsAdmin(QuarantineSession s) => s.Items.Any(i => i.Status == QuarantineStatus.Quarantined && i.Error.StartsWith("denied:"));

    /// <summary>Delete the session for good. Returns false when some files need administrator rights to delete.</summary>
    public static bool Purge(QuarantineSession s) => TryDeleteDir(s.Dir);

    public static int PurgeOlderThan(TimeSpan age)
    {
        int n = 0;
        foreach (var s in List())
            if (DateTime.Now - s.Created > age && Purge(s)) n++;
        return n;
    }

    static bool TryDeleteDir(string dir)
    {
        try
        {
            if (!Directory.Exists(dir)) return true;
            foreach (var f in Directory.EnumerateFileSystemEntries(dir, "*", SearchOption.AllDirectories))
                try { File.SetAttributes(f, FileAttributes.Normal); } catch { }
            Directory.Delete(dir, true);
            return true;
        }
        catch { return false; }
    }

    // ------------------------------------------------------------------ elevation
    /// <summary>
    /// Run "apply", "restore" or "purge" on a session in an elevated copy of Max Scanning and wait for it.
    /// Returns false when the user declined the UAC prompt.
    /// </summary>
    public static bool RunElevated(string op, QuarantineSession s, IntPtr owner)
    {
        string exe = Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "MaxScanning.exe");
        var sei = new Native.SHELLEXECUTEINFO
        {
            cbSize = Marshal.SizeOf<Native.SHELLEXECUTEINFO>(), fMask = 0x40 /* NOCLOSEPROCESS */, hwnd = owner,
            lpVerb = "runas", lpFile = exe, lpParameters = $"--quarantine {op} \"{s.Dir}\"", nShow = 0,
        };
        if (!Native.ShellExecuteExW(ref sei))
        {
            int err = Marshal.GetLastWin32Error();
            if (err == 1223) return false;
            throw new Win32Exception(err);
        }
        if (sei.hProcess != IntPtr.Zero)
        {
            WaitForSingleObject(sei.hProcess, 10 * 60 * 1000);
            CloseHandle(sei.hProcess);
        }
        return true;
    }

    /// <summary>Entry point of the elevated helper (Cli).</summary>
    public static int RunHelper(string op, string dir)
    {
        if (!IsInsideRoot(dir)) return 2;
        var s = Load(dir);
        switch (op)
        {
            case "apply": Apply(s); break;
            case "restore": Restore(s); break;
            case "purge": return Purge(s) ? 0 : 1;
            default: return 2;
        }
        return 0;
    }

    /// <summary>The helper only ever touches session folders under the quarantine root.</summary>
    static bool IsInsideRoot(string dir)
    {
        try { return LeftoverScanner.IsUnder(Path.GetFullPath(dir), Root) && !Path.GetFullPath(dir).TrimEnd('\\').Equals(Root.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
        catch { return false; }
    }

    // ------------------------------------------------------------------ helpers
    static (RegistryHive, string) Split(string path)
    {
        int i = path.IndexOf('\\');
        string hive = path[..i], sub = path[(i + 1)..];
        return (hive.ToUpperInvariant() switch
        {
            "HKEY_CURRENT_USER" or "HKCU" => RegistryHive.CurrentUser,
            "HKEY_LOCAL_MACHINE" or "HKLM" => RegistryHive.LocalMachine,
            _ => throw new ArgumentException("Unsupported hive: " + hive),
        }, sub);
    }

    static RegistryView View(QuarantineItem it) => it.Wow32 ? RegistryView.Registry32 : RegistryView.Registry64;
    static string RegView(QuarantineItem it) => it.Wow32 ? "/reg:32" : "/reg:64";

    static int Reg(string args)
    {
        var psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe"), args)
            { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        string err = p.StandardError.ReadToEnd();
        if (!p.WaitForExit(60_000)) { try { p.Kill(); } catch { } return -1; }
        if (p.ExitCode != 0 && err.Contains("denied", StringComparison.OrdinalIgnoreCase)) throw new UnauthorizedAccessException(err.Trim());
        return p.ExitCode;
    }

    [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
}
