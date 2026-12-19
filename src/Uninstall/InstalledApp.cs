using Microsoft.Win32;

namespace MaxScanning.Uninstall;

/// <summary>Where an app's install folder came from, best evidence first.</summary>
public enum LocationSource { None, InstallLocation, DisplayIcon, UninstallString, NameMatch, MsiComponents, SteamManifest, StorePackage }

public enum AppKind { Win32, Store }

/// <summary>One entry of the Windows "installed programs" list (an Uninstall registry key).</summary>
public sealed class InstalledApp
{
    public AppKind Kind = AppKind.Win32;
    public string KeyName = "";          // Uninstall subkey, or the package full name for Store apps
    public string PackageName = "", PackageFamilyName = "";
    public RegistryHive Hive;
    public RegistryView View;
    public string Name = "", Publisher = "", Version = "";
    public string UninstallString = "", QuietUninstallString = "";
    public string InstallLocationRaw = "", DisplayIcon = "";
    public bool IsMsi;
    public string ProductCode = "";      // {GUID} for Windows Installer products
    public DateTime? InstallDate;
    public long EstimatedBytes;          // EstimatedSize value (often missing or stale)

    // resolved by LocationFinder
    public string Location = "";
    public LocationSource LocationSource;
    public string LocationEvidence = "";
    public bool SharedLocation;          // another app resolves to the same folder (Steam, Office, launchers)

    // filled in by the size pass; -1 = not measured
    public long MeasuredBytes = -1;

    public bool IsUserScope => Hive == RegistryHive.CurrentUser;
    public bool Is32BitView => View == RegistryView.Registry32 && Environment.Is64BitOperatingSystem;
    public long SizeBytes => MeasuredBytes >= 0 ? MeasuredBytes : EstimatedBytes;
    public bool HasLocation => Location.Length > 0;

    public bool IsStore => Kind == AppKind.Store;

    public string RegistryPath => IsStore ? "Appx: " + KeyName :
        (Hive == RegistryHive.CurrentUser ? @"HKEY_CURRENT_USER\" : @"HKEY_LOCAL_MACHINE\") +
        (Is32BitView ? AppRegistry.UninstallKey32 : AppRegistry.UninstallKey) + "\\" + KeyName;

    /// <summary>High = the app told us; Medium = derived from one of its own paths; Low = guessed from its name.</summary>
    public string Confidence => LocationSource switch
    {
        LocationSource.InstallLocation or LocationSource.SteamManifest or LocationSource.StorePackage => "High",
        LocationSource.DisplayIcon or LocationSource.UninstallString or LocationSource.MsiComponents => "Medium",
        LocationSource.NameMatch => "Low",
        _ => "",
    };

    public override string ToString() => Name;
}
