using System.Security;

namespace NemoPc.Core.Startup;

/// <summary>
/// Définition XML de la tâche planifiée « démarrage avec Windows » (pure, testable). Le point crucial : le déclencheur
/// d'ouverture de session DOIT nommer l'utilisateur (<c>UserId</c>). Sans lui, Windows le lit comme « à l'ouverture de
/// session de N'IMPORTE QUEL utilisateur », ce qui exige les droits administrateur : <c>schtasks /Create</c> répondait
/// « Accès refusé », le démarrage automatique n'a donc JAMAIS été activé et, après un redémarrage, le PC n'était plus
/// surveillé (pas de verrou) tant que l'élève ne relançait pas l'application à la main.
/// </summary>
public static class AutostartTask
{
    public static string Xml(string exePath, string userId)
    {
        var user = SecurityElement.Escape(userId);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <LogonTrigger>
                  <Enabled>true</Enabled>
                  <UserId>{user}</UserId>
                </LogonTrigger>
              </Triggers>
              <Principals>
                <Principal id="Author">
                  <UserId>{user}</UserId>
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
                  <Command>{SecurityElement.Escape(exePath)}</Command>
                  <Arguments>--tray</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }
}
