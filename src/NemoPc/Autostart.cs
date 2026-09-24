using System.Diagnostics;
using Microsoft.Win32;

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

    public static bool IsEnabled() => RunSchtasks($"/Query /TN \"{TaskName}\"").ExitCode == 0;

    public static void Set(bool enabled)
    {
        RemoveLegacyRunKey(); // migration : une seule source de vérité pour le démarrage automatique
        if (!enabled)
        {
            RunSchtasks($"/Delete /TN \"{TaskName}\" /F");
            return;
        }

        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Chemin de l'application inconnu.");
        var xmlPath = Path.Combine(Path.GetTempPath(), $"nemopc-task-{Guid.NewGuid():N}.xml");
        File.WriteAllText(xmlPath, TaskXml(exe), System.Text.Encoding.Unicode);
        try
        {
            var result = RunSchtasks($"/Create /TN \"{TaskName}\" /XML \"{xmlPath}\" /F");
            if (result.ExitCode != 0) throw new InvalidOperationException("schtasks a échoué : " + result.Output);
        }
        finally
        {
            try { File.Delete(xmlPath); } catch (IOException) { /* fichier temporaire, tant pis */ }
        }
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

    /// <summary>Déclenchement à l'ouverture de session (utilisateur courant, pas de privilège admin) + relance
    /// automatique jusqu'à 3 fois si l'app se termine en erreur (crash), toutes les minutes.</summary>
    private static string TaskXml(string exePath) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <Triggers>
            <LogonTrigger>
              <Enabled>true</Enabled>
            </LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <LogonType>InteractiveToken</LogonType>
              <RunLevel>LeastPrivilege</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <RestartOnFailure>
              <Interval>PT1M</Interval>
              <Count>3</Count>
            </RestartOnFailure>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{System.Security.SecurityElement.Escape(exePath)}</Command>
              <Arguments>--tray</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;
}
