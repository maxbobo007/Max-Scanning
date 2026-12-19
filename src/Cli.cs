using System.Diagnostics;
using System.Text;
using MaxScanning.Core;
using MaxScanning.Scan;

namespace MaxScanning;

/// <summary>Headless commands: --bench, --export, --snapshot. Output goes to the attached console or --out file.</summary>
internal static class Cli
{
    [System.Runtime.InteropServices.DllImport("kernel32.dll")] static extern bool AttachConsole(int pid);

    public static bool IsCli(string[] args) => args.Any(a => a is "--bench" or "--verify" or "--export" or "--save-snapshot" or "--programs" or "--leftovers" or "--quarantine" or "--help" or "-h" or "/?");

    public static int Run(string[] args)
    {
        AttachConsole(-1);
        string Arg(string k) { int i = Array.IndexOf(args, k); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
        var outPath = Arg("--out");
        var sb = new StringBuilder();
        void W(string s) { sb.AppendLine(s); Console.WriteLine(s); }
        try
        {
            if (args.Contains("--help") || args.Contains("-h") || args.Contains("/?"))
            {
                W(HelpText);
                return 0;
            }
            if (args.Contains("--programs")) { Programs(args.Contains("--sizes"), W); return 0; }
            if (args.Contains("--leftovers")) { Leftovers(Arg("--leftovers") ?? "", W); return 0; }
            if (args.Contains("--quarantine"))
            {
                // elevated helper started by the GUI: --quarantine apply|restore|purge "<session dir>"
                int qi = Array.IndexOf(args, "--quarantine");
                if (qi + 2 >= args.Length) { W("usage: --quarantine apply|restore|purge <session dir>"); return 2; }
                return Uninstall.Quarantine.RunHelper(args[qi + 1], args[qi + 2]);
            }
            string path = args.FirstOrDefault(a => !a.StartsWith("--") && a != outPath && a != Arg("--export") && a != Arg("--save-snapshot") && a != Arg("--filter") && a != Arg("--threads") && a != Arg("--preset")) ?? "C:\\";
            var opt = new ScanOptions { AlternateStreams = args.Contains("--ads"), PreferMft = !args.Contains("--no-mft") };
            if (int.TryParse(Arg("--threads"), out int th)) opt.Threads = th;

            if (args.Contains("--verify"))
            {
                // accuracy check: MFT vs enumeration on the same path
                W($"verify {path}  admin={Native.IsAdmin()}");
                var a = Measure(path, new ScanOptions { PreferMft = true, Threads = opt.Threads }, W);
                var b = Measure(path, new ScanOptions { PreferMft = false, Threads = opt.Threads }, W);
                Compare(a, b, W);
                return 0;
            }

            var tree = Measure(path, opt, W);
            if (args.Contains("--bench")) Top(tree, W, 15);

            string exp = Arg("--export");
            if (exp != null)
            {
                var preset = IO.ExportPreset.BuiltIn().FirstOrDefault(p => p.Name.Equals(Arg("--preset") ?? "CSV", StringComparison.OrdinalIgnoreCase)) ?? IO.ExportPreset.BuiltIn()[0];
                var filter = new Filter.FilterSet(Arg("--filter") ?? "");
                File.WriteAllText(exp, IO.Exporter.Export(tree, tree.Root, preset, filter), new UTF8Encoding(true));
                W("exported " + exp);
            }
            string snap = Arg("--save-snapshot");
            if (snap != null) { IO.Snapshot.Save(tree, snap); W("snapshot " + snap); }
            return 0;
        }
        catch (Exception ex) { W("ERROR: " + ex); return 1; }
        finally { if (outPath != null) File.WriteAllText(outPath, sb.ToString()); }
    }

    /// <summary>List installed programs with where they live and how sure we are (TSV-friendly, one per line).</summary>
    static void Programs(bool sizes, Action<string> W)
    {
        var sw = Stopwatch.StartNew();
        var apps = Uninstall.AppRegistry.Enumerate();
        long enumMs = sw.ElapsedMilliseconds;
        if (sizes)
            Parallel.ForEach(apps.Where(a => a.HasLocation).GroupBy(a => a.Location, StringComparer.OrdinalIgnoreCase),
                new ParallelOptions { MaxDegreeOfParallelism = 2 }, g =>
                {
                    long v = 0;
                    try { var t = DirScanner.ScanSub(g.Key, new ScanOptions { PreferMft = false }, CancellationToken.None); v = t.Root >= 0 ? t.Size[t.Root] : 0; } catch { }
                    foreach (var a in g) a.MeasuredBytes = v;
                });
        W("name\tversion\tpublisher\tsize\tconfidence\tsource\tlocation\tshared\tscope\tuninstall");
        foreach (var a in apps)
        {
            var (f, ar) = Uninstall.UninstallRunner.BuildCommand(a);
            W(string.Join('\t', a.Name, a.Version, a.Publisher, a.SizeBytes > 0 ? (a.MeasuredBytes >= 0 ? "" : "~") + Fmt(a.SizeBytes) : "",
                a.Confidence, a.HasLocation ? a.LocationSource.ToString() : "", a.Location, a.SharedLocation ? "shared" : "",
                (a.IsUserScope ? "user" : "machine") + (a.Is32BitView ? "/x86" : ""), (f + " " + ar).Trim()));
        }
        int found = apps.Count(a => a.HasLocation);
        W($"# {apps.Count} programs in {enumMs} ms, install folder found for {found} ({(apps.Count > 0 ? found * 100 / apps.Count : 0)}%), total {sw.ElapsedMilliseconds} ms");
    }

    /// <summary>Read-only: what would be proposed as leftovers of the installed program whose name contains <paramref name="query"/>.</summary>
    static void Leftovers(string query, Action<string> W)
    {
        var apps = Uninstall.AppRegistry.Enumerate();
        var hits = apps.Where(a => a.Name.Contains(query, StringComparison.OrdinalIgnoreCase)).ToList();
        if (query.Length == 0 || hits.Count == 0) { W($"no installed program matches \"{query}\""); return; }
        if (hits.Count > 1) { W($"{hits.Count} programs match, be more specific:"); foreach (var h in hits) W("  " + h.Name); return; }
        var app = hits[0];
        W($"{app.Name} {app.Version}  [{app.Publisher}]  location: {(app.HasLocation ? app.Location + " (" + app.LocationSource + ")" : "-")}");
        W("(scan as if it was force-removed; nothing is changed)");
        var sw = Stopwatch.StartNew();
        var found = Uninstall.LeftoverScanner.Scan(app, apps, includeUninstallEntry: true);
        foreach (var l in found)
            W($"{(l.Selected ? "[x]" : "[ ]")} {l.Confidence} {l.Kind,-13} {(l.IsRegistry ? "" : Fmt(l.Bytes)),9}  {l.Display}   <- {l.Reason}");
        W($"# {found.Count} items in {sw.ElapsedMilliseconds} ms");
    }

    static FileTree Measure(string path, ScanOptions opt, Action<string> W)
    {
        GC.Collect();
        long mem0 = GC.GetTotalMemory(true);
        var prog = new ScanProgress();
        prog.Log += (m, warn) => { if (!warn || prog.Errors < 5) W((warn ? "  warn: " : "  info: ") + m); };
        var sw = Stopwatch.StartNew();
        var t = ScanEngine.Scan(path, opt, prog, new ScanPauseToken(), CancellationToken.None);
        sw.Stop();
        long mem = GC.GetTotalMemory(true) - mem0;
        int r = t.Root;
        W($"[{t.ScanMethod}] {path}: {sw.Elapsed.TotalMilliseconds:F0} ms | files {t.Files[r]:N0} dirs {t.Dirs[r]:N0} | size {t.Size[r]:N0} B ({Fmt(t.Size[r])}) | on disk {t.Alloc[r]:N0} ({Fmt(t.Alloc[r])}) | nodes {t.Count:N0} | heap {Fmt(mem)} | errors {prog.Errors}");
        if (t.RootIsVolume) W($"   used on volume {Fmt(t.VolumeTotal - t.VolumeFree)} vs scanned on-disk {Fmt(t.Alloc[r])}");
        if (t.RootIsVolume) W($"   volume total {Fmt(t.VolumeTotal)} free {Fmt(t.VolumeFree)} unknown {Fmt(t.UnknownNode >= 0 ? t.Size[t.UnknownNode] : 0)}");
        return t;
    }

    static void Top(FileTree t, Action<string> W, int n)
    {
        foreach (int c in t.ChildrenOf(t.Root).ToArray().Take(n))
            W($"   {Fmt(t.Size[c]),10}  {t.Files[c],10:N0} files  {t.Name(c)}");
    }

    static void Compare(FileTree a, FileTree b, Action<string> W)
    {
        W($"delta size {a.Size[a.Root] - b.Size[b.Root]:N0} B, files {a.Files[a.Root] - b.Files[b.Root]:N0}, dirs {a.Dirs[a.Root] - b.Dirs[b.Root]:N0}");
        var mapB = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (int c in b.ChildrenOf(b.Root)) mapB[b.Name(c)] = c;
        int shown = 0;
        foreach (int c in a.ChildrenOf(a.Root))
        {
            if (a.IsVirtual(c)) continue;
            string nm = a.Name(c);
            if (!mapB.TryGetValue(nm, out int d)) { if (shown++ < 25) W($"   only in A: {nm} {Fmt(a.Size[c])}"); continue; }
            if (a.Size[c] != b.Size[d] || a.Files[c] != b.Files[d] || a.Alloc[c] != b.Alloc[d])
                if (shown++ < 25) W($"   diff {nm}: A size {Fmt(a.Size[c])} alloc {Fmt(a.Alloc[c])} files {a.Files[c]:N0} hl {HardlinkBytes(a, c)} | B size {Fmt(b.Size[d])} alloc {Fmt(b.Alloc[d])} files {b.Files[d]:N0}");
        }
        W(shown == 0 ? "   top-level entries identical" : $"   {shown} differences");
    }

    static string HardlinkBytes(FileTree t, int root)
    {
        long n = 0, bytes = 0;
        var st = new Stack<int>(); st.Push(root);
        while (st.Count > 0) { int v = st.Pop(); if ((t.Flags[v] & NodeFlags.Hardlink) != 0) { n++; bytes += t.OwnSize[v]; } foreach (int c in t.ChildrenOf(v)) st.Push(c); }
        return n == 0 ? "-" : $"{n:N0}/{Fmt(bytes)}";
    }

    public static string Fmt(long b) => Util.FormatSize(b);

    public const string HelpText = """
Max Scanning — command line
  MaxScanning.exe [path]                         open GUI and scan path
  MaxScanning.exe --load file.mscan              open GUI with a snapshot
  MaxScanning.exe <path> --bench [--out f.txt]   headless scan, print totals and top folders
  MaxScanning.exe <path> --verify                compare MFT scan with enumeration (accuracy check)
  MaxScanning.exe <path> --export out.csv [--preset CSV|TXT|Tree|HTML|JSON] [--filter "*.mp4;>100mb"]
  MaxScanning.exe <path> --save-snapshot out.mscan
  MaxScanning.exe --programs [--sizes] [--out f.txt]  list installed programs (tab-separated), --sizes measures folders
  MaxScanning.exe --leftovers "<name>" [--out f.txt] show what a forced removal of that program would clean (read-only)
  options: --ads (alternate data streams)  --no-mft  --threads N  --filter "<filter>"
""";
}
