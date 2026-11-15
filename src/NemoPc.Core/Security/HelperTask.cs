namespace NemoPc.Core.Security;

/// <summary>La tâche planifiée du surveillant : compte SYSTEM, exécutable du dossier protégé, argument fixe.</summary>
public static class HelperTask
{
    /// <summary>Tâche SYSTEM : au démarrage du PC et à chaque connexion (si elle s'était arrêtée), relancée en cas d'échec,
    /// sans limite de durée, y compris sur batterie. Aucun argument venu de l'élève.</summary>
    public static string Xml(string exePath) => $"""
        <?xml version="1.0" encoding="UTF-16"?>
        <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
          <RegistrationInfo>
            <Description>Nemo PC : blocage de sites (fichier hosts). Programme protégé dans Program Files.</Description>
          </RegistrationInfo>
          <Triggers>
            <BootTrigger><Enabled>true</Enabled></BootTrigger>
            <LogonTrigger><Enabled>true</Enabled></LogonTrigger>
          </Triggers>
          <Principals>
            <Principal id="Author">
              <UserId>S-1-5-18</UserId>
              <RunLevel>HighestAvailable</RunLevel>
            </Principal>
          </Principals>
          <Settings>
            <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
            <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>
            <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
            <StartWhenAvailable>true</StartWhenAvailable>
            <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
            <RestartOnFailure>
              <Interval>PT1M</Interval>
              <Count>999</Count>
            </RestartOnFailure>
          </Settings>
          <Actions Context="Author">
            <Exec>
              <Command>{System.Security.SecurityElement.Escape(exePath)}</Command>
              <Arguments>--serve</Arguments>
            </Exec>
          </Actions>
        </Task>
        """;

}
