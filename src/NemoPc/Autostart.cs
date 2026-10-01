using System.Diagnostics;
using Microsoft.Win32;
using NemoPc.Core.Startup;

namespace NemoPc;

/// <summary>
/// Démarrage avec Windows, via une tâche planifiée (utilisateur courant, sans élévation) plutôt que la clé de
/// registre <c>Run</c> : seule une tâche planifiée sait relancer automatiquement l'app si elle plante
/// (<c>RestartOnFailure</c>) — le Registre ne sait faire que le lancement initial.
/// </summary>
internal static class Autostart
{
    private const string TaskName = "NemoPc";
    private const string LegacyRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string LegacyValueName = "NemoPc";

    public static bool IsEnabled() => RunSchtasks($"/Query /TN \"{TaskName}\"").ExitCode == 0 || HasRunKey();

    public static void Set(bool enabled)
    {
        if (!enabled)
        {
            RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
            RemoveLegacyRunKey();
            return;
        }

        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'application inconnu.");
        var xmlPath = Path.Combine(Path.GetTempPath(), $"nemopc-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(xmlPath, AutostartTask.Xml(exe, CurrentUser()), System.Text.Encoding.Unicode);
        try
        {
            var result = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            if (result.ExitCode == 0)
            {
                RemoveLegacyRunKey(); // la tâche est en place : une seule source de vérité pour le démarrage automatique
                return;
            }
            // Repli : la clé Run de l'utilisateur ne demande aucun droit. Moins robuste (pas de relance après un plantage)
            // mais l'app démarre au moins avec Windows — avant, un échec de schtasks laissait le PC SANS surveillance.
            Log.Warn("Tâche planifiée impossible (" + result.Output.Trim() + ") : repli sur la clé de démarrage de l'utilisateur.");
            SetRunKey(exe);
        }
        finally
        {
            try { File.Delete(xmlPath); } catch (IOException) { /* fichier temporaire, tant pis */ }
        }
    }

    private static string CurrentUser() => System.Security.Principal.WindowsIdentity.GetCurrent().Name;

    private static bool HasRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey);
            return key?.GetValue(LegacyValueName) is string;
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException) { return false; }
    }

    private static void SetRunKey(string exe)
    {
        using var key = Registry.CurrentUser.CreateSubKey(LegacyRunKey, writable: true);
        key.SetValue(LegacyValueName, $"\"{exe}\" --tray");
    }

    private static void RemoveLegacyRunKey()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(LegacyRunKey, writable: true);
            key?.DeleteValue(LegacyValueName, throwOnMissingValue: false);
        }
        catch (Exception ex) when (ex is System.Security.SecurityException or UnauthorizedAccessException)
        {
            Log.Warn("Nettoyage de l'ancienne clé de démarrage impossible : " + ex.Message);
        }
    }

    private static (int ExitCode, string Output) RunSchtasks(string arguments)
    {
        using var process = Process.Start(new ProcessStartInfo("schtasks.exe", arguments)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        }) ?? throw new InvalidOperationException("schtasks.exe introuvable.");
        var output = process.StandardOutput.ReadToEnd() + process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output);
    }
}
