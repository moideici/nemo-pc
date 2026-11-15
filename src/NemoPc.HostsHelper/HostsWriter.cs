using Microsoft.Win32;
using NemoPc.Core.Security;

namespace NemoPc.HostsHelper;

/// <summary>Écrit le fichier hosts (domaines revalidés par <see cref="HostsFile.Rewrite"/>) et la stratégie « DNS sécurisé
/// désactivé » des navigateurs, sans laquelle le fichier hosts ne bloque rien dans Chrome, Edge, Brave ou Firefox.</summary>
internal static class HostsWriter
{
    private static readonly string HostsPath = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "drivers", "etc", "hosts");

    /// <summary>Chrome, Edge et Brave : valeur chaîne <c>DnsOverHttpsMode = off</c>.</summary>
    private static readonly (string Name, string Path)[] ChromiumPolicies =
    {
        ("Edge", @"SOFTWARE\Policies\Microsoft\Edge"),
        ("Chrome", @"SOFTWARE\Policies\Google\Chrome"),
        ("Brave", @"SOFTWARE\Policies\BraveSoftware\Brave"),
    };

    /// <summary>Firefox (et dérivés qui lisent ses stratégies) : <c>DNSOverHTTPS\Enabled = 0</c>, verrouillé.</summary>
    private const string FirefoxDoh = @"SOFTWARE\Policies\Mozilla\Firefox\DNSOverHTTPS";

    /// <summary>Applique exactement cette liste (déjà triée par <see cref="HostsDomains.Sanitize"/>) ; liste vide = tout débloquer.</summary>
    public static void Apply(IReadOnlyList<string> domains)
    {
        var existing = File.Exists(HostsPath) ? File.ReadAllLines(HostsPath) : [];
        var lines = HostsFile.Rewrite(existing, domains);
        if (!lines.SequenceEqual(existing)) WriteWithRetry(lines);
        SetSecureDnsBlocked(domains.Count > 0);
    }

    private static void WriteWithRetry(List<string> lines)
    {
        var dir = Path.GetDirectoryName(HostsPath)!;
        var temp = Path.Combine(dir, "hosts.nemo.tmp");
        Exception? last = null;
        for (var attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                File.WriteAllLines(temp, lines);
                File.Copy(temp, HostsPath, overwrite: true);
                File.Delete(temp);
                return;
            }
            catch (IOException ex)
            {
                last = ex;
                Thread.Sleep(300);
            }
        }
        throw last ?? new IOException("Écriture du fichier hosts impossible.");
    }

    private static void SetSecureDnsBlocked(bool blocked)
    {
        foreach (var (name, path) in ChromiumPolicies)
        {
            try
            {
                if (blocked)
                {
                    using var key = Registry.LocalMachine.CreateSubKey(path);
                    key.SetValue("DnsOverHttpsMode", "off", RegistryValueKind.String);
                }
                else
                {
                    using var key = Registry.LocalMachine.OpenSubKey(path, writable: true);
                    key?.DeleteValue("DnsOverHttpsMode", throwOnMissingValue: false);
                }
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
            {
                HelperLog.Warn($"DNS sécurisé ({name}) non modifié : {ex.Message}");
            }
        }
        try
        {
            if (blocked)
            {
                using var key = Registry.LocalMachine.CreateSubKey(FirefoxDoh);
                key.SetValue("Enabled", 0, RegistryValueKind.DWord);
                key.SetValue("Locked", 1, RegistryValueKind.DWord);
            }
            else
            {
                using (var key = Registry.LocalMachine.OpenSubKey(FirefoxDoh, writable: true))
                {
                    key?.DeleteValue("Enabled", throwOnMissingValue: false);
                    key?.DeleteValue("Locked", throwOnMissingValue: false);
                }
                using var parent = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Mozilla\Firefox", writable: true);
                using var doh = parent?.OpenSubKey("DNSOverHTTPS");
                if (doh is not null && doh.ValueCount == 0 && doh.SubKeyCount == 0) parent!.DeleteSubKey("DNSOverHTTPS", throwOnMissingSubKey: false);
            }
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException or InvalidOperationException)
        {
            HelperLog.Warn($"DNS sécurisé (Firefox) non modifié : {ex.Message}");
        }
    }
}
