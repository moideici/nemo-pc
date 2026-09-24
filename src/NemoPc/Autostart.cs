using Microsoft.Win32;

namespace NemoPc;

/// <summary>Démarrage avec Windows (clé Run de l'utilisateur, sans droits administrateur).</summary>
internal static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "NemoPc";

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) is string;
    }

    public static void Set(bool enabled)
    {
        using var key = Registry.CurrentUser.CreateSubKey(RunKey);
        if (enabled)
        {
            var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'application inconnu.");
            key.SetValue(ValueName, $"\"{exe}\" --tray");
        }
        else key.DeleteValue(ValueName, throwOnMissingValue: false);
    }
}
