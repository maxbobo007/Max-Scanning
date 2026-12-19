using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.Win32;

namespace MaxScanning.Uninstall;

/// <summary>
/// Microsoft Store / MSIX apps of the current user. They have no Uninstall registry key; PowerShell's Appx module lists
/// and removes them, and each package's AppxManifest.xml gives its display name and publisher.
/// </summary>
public static class StoreApps
{
    const string ListScript =
        "[Console]::OutputEncoding=[Text.Encoding]::UTF8;" +
        "Get-AppxPackage -PackageTypeFilter Main | Where-Object { -not $_.IsFramework -and $_.SignatureKind -ne 'System' -and -not $_.NonRemovable } | " +
        "Select-Object Name,PackageFullName,PackageFamilyName,InstallLocation,Version,SignatureKind | ConvertTo-Json -Compress";

    public static List<InstalledApp> Enumerate()
    {
        var list = new List<InstalledApp>();
        string json = RunPowerShell(ListScript, TimeSpan.FromSeconds(30));
        if (string.IsNullOrWhiteSpace(json)) return list;
        try
        {
            using var doc = JsonDocument.Parse(json);
            var items = doc.RootElement.ValueKind == JsonValueKind.Array ? doc.RootElement.EnumerateArray().ToList() : new List<JsonElement> { doc.RootElement };
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            foreach (var e in items)
            {
                string S(string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
                string loc = S("InstallLocation");
                if (loc.Length == 0 || (win.Length > 0 && loc.StartsWith(win, StringComparison.OrdinalIgnoreCase))) continue;
                var app = new InstalledApp
                {
                    Kind = AppKind.Store, KeyName = S("PackageFullName"), PackageName = S("Name"), PackageFamilyName = S("PackageFamilyName"),
                    Name = S("Name"), Version = S("Version"), Hive = RegistryHive.CurrentUser, View = RegistryView.Registry64,
                    Location = loc, LocationSource = LocationSource.StorePackage, LocationEvidence = "Appx package",
                };
                ReadManifest(app);
                if (app.Name.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) app.Name = app.PackageName;
                try { app.InstallDate = Directory.GetCreationTime(loc); } catch { }
                list.Add(app);
            }
        }
        catch { }
        return list;
    }

    static void ReadManifest(InstalledApp a)
    {
        try
        {
            string file = Path.Combine(a.Location, "AppxManifest.xml");
            if (!File.Exists(file)) return;
            var x = XDocument.Load(file);
            var props = x.Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties");
            string Prop(string n) => props?.Elements().FirstOrDefault(e => e.Name.LocalName == n)?.Value?.Trim() ?? "";
            string name = Resolve(a, Prop("DisplayName")), pub = Resolve(a, Prop("PublisherDisplayName"));
            if (name.Length > 0) a.Name = name;
            if (pub.Length > 0) a.Publisher = pub;
        }
        catch { }
    }

    /// <summary>Turn "ms-resource:AppName" into the localized string through the package's resources.</summary>
    static string Resolve(InstalledApp a, string value)
    {
        if (!value.StartsWith("ms-resource:", StringComparison.OrdinalIgnoreCase)) return value;
        string res = value["ms-resource:".Length..];
        var tries = new List<string>();
        if (res.StartsWith("//")) tries.Add("ms-resource:" + res);
        else if (res.StartsWith('/')) tries.Add($"ms-resource://{a.PackageName}{res}");
        else
        {
            if (!res.Contains('/')) tries.Add($"ms-resource://{a.PackageName}/Resources/{res}");
            tries.Add($"ms-resource://{a.PackageName}/{res}");
        }
        foreach (var t in tries)
        {
            var sb = new StringBuilder(1024);
            if (SHLoadIndirectString($"@{{{a.KeyName}?{t}}}", sb, sb.Capacity, IntPtr.Zero) == 0 && sb.Length > 0) return sb.ToString();
        }
        return "";
    }

    /// <summary>Command that removes the package for the current user.</summary>
    public static (string File, string Args) RemoveCommand(InstalledApp a) =>
        ("powershell.exe", $"-NoProfile -NonInteractive -WindowStyle Hidden -Command \"Remove-AppxPackage -Package '{a.KeyName.Replace("'", "''")}'\"");

    public static bool IsInstalled(InstalledApp a)
    {
        string name = a.PackageName.Replace("'", "''"), full = a.KeyName.Replace("'", "''");
        string r = RunPowerShell($"if (Get-AppxPackage -Name '{name}' | Where-Object {{ $_.PackageFullName -eq '{full}' }}) {{ 'yes' }} else {{ 'no' }}", TimeSpan.FromSeconds(20));
        return r == null || !r.Trim().Equals("no", StringComparison.OrdinalIgnoreCase); // unknown counts as installed
    }

    static string RunPowerShell(string script, TimeSpan timeout)
    {
        try
        {
            var psi = new ProcessStartInfo("powershell.exe", "-NoProfile -NonInteractive -ExecutionPolicy Bypass -Command -")
            {
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true,
                RedirectStandardError = true, StandardOutputEncoding = Encoding.UTF8,
            };
            using var p = Process.Start(psi);
            if (p == null) return null;
            p.StandardInput.WriteLine(script);
            p.StandardInput.Close();
            var stdout = p.StandardOutput.ReadToEndAsync();
            _ = p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit((int)timeout.TotalMilliseconds)) { try { p.Kill(true); } catch { } return null; }
            return stdout.Result;
        }
        catch { return null; }
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode)]
    static extern int SHLoadIndirectString(string source, StringBuilder outBuf, int cch, IntPtr reserved);
}
