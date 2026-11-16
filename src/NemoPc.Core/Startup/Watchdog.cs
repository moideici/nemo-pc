using System.Security;
using NemoPc.Core.Models;
using NemoPc.Core.Storage;

namespace NemoPc.Core.Startup;

/// <summary>
/// La garde du verrou (revue sécurité tour 3, M5) : une 2e tâche planifiée, <see cref="TaskName"/>, lance <c>NemoPc.exe --watchdog</c> toutes les
/// <see cref="Interval"/>. Si l'app tourne déjà, ce lancement se tait et s'arrête (instance unique). Sinon (app tuée, plantée), elle se relance
/// SEULEMENT pendant un créneau du planning (ou juste avant) ou si un verrou interrompu est à reprendre : en dehors, « Quitter » reste respecté.
/// Ce n'est pas une protection contre un élève déterminé (la tâche est à son nom, il peut la supprimer) : c'est le signe de vie envoyé au
/// serveur pendant le verrou (<c>POST /api/lock/heartbeat</c>) qui rend ce cas visible côté parent.
/// </summary>
public static class Watchdog
{
    public const string TaskName = "NemoPcGarde";
    public const string Argument = "--watchdog";
    public static readonly TimeSpan Interval = TimeSpan.FromMinutes(2);
    /// <summary>La garde relance déjà un peu avant le début : l'app prépare la séance (pré-construction) et avertit l'élève.</summary>
    public static readonly TimeSpan Lead = TimeSpan.FromMinutes(10);
    /// <summary>Un verrou interrompu plus vieux que ça n'est plus à reprendre (aucun créneau ne dure autant).</summary>
    public static readonly TimeSpan ResumableMaxAge = TimeSpan.FromHours(4);

    /// <summary>La garde doit-elle relancer l'app maintenant ? Planning en cache (même ancien : mieux vaut relancer pour rien que laisser un
    /// créneau sans surveillance) et verrou interrompu.</summary>
    public static bool ShouldRelaunch(Plan? plan, ResumableSession? resumable, DateTimeOffset now)
    {
        if (resumable is not null && now - resumable.SavedAt < ResumableMaxAge && now < resumable.Session.EndsAt) return true;
        return plan?.AllSessions.Any(s => s.StartsAt - Lead <= now && now < s.EndsAt) == true;
    }

    /// <summary>
    /// La tâche de la garde (utilisateur courant, sans élévation) : un déclencheur horaire répété toutes les <see cref="Interval"/>, sans fin.
    /// <c>IgnoreNew</c> : tant que l'instance relancée par la garde tourne, la tâche ne relance rien ; <c>PT0S</c> : jamais arrêtée au bout de
    /// 72 h (valeur par défaut de Windows), puisque l'app relancée EST l'instance de la tâche.
    /// </summary>
    public static string TaskXml(string exePath, string userId)
    {
        var user = SecurityElement.Escape(userId);
        return $"""
            <?xml version="1.0" encoding="UTF-16"?>
            <Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
              <Triggers>
                <TimeTrigger>
                  <StartBoundary>2026-01-01T00:00:00</StartBoundary>
                  <Enabled>true</Enabled>
                  <Repetition>
                    <Interval>PT{(int)Interval.TotalMinutes}M</Interval>
                    <StopAtDurationEnd>false</StopAtDurationEnd>
                  </Repetition>
                </TimeTrigger>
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
                <StartWhenAvailable>false</StartWhenAvailable>
                <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>
                <Hidden>true</Hidden>
              </Settings>
              <Actions Context="Author">
                <Exec>
                  <Command>{SecurityElement.Escape(exePath)}</Command>
                  <Arguments>{Argument}</Arguments>
                </Exec>
              </Actions>
            </Task>
            """;
    }
}
