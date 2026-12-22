using NemoPc.Core.Scheduling;
using Xunit;

namespace NemoPc.Tests;

/// <summary>L'interrupteur « Bloquer le PC pendant mes séances » : une seule source (le serveur), le choix local la suit.</summary>
public class LockSwitchTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 22, 17, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Eteint_par_defaut_le_PC_ne_peut_pas_bloquer()
    {
        Assert.False(new SchedulerOptions().CanLock(Now));
    }

    [Fact]
    public void Le_serveur_allume_le_PC_suit_sans_second_interrupteur()
    {
        var on = LockSwitch.Follow(new SchedulerOptions(), true, null);
        Assert.True(on.LockEnabled);
        Assert.True(on.LocalLockOptIn);
        Assert.True(on.CanLock(Now));
    }

    [Fact]
    public void Le_serveur_eteint_le_PC_suit_meme_si_l_ancien_choix_local_etait_allume()
    {
        var oldLocalOn = new SchedulerOptions { LocalLockOptIn = true, LockEnabled = true };
        var off = LockSwitch.Follow(oldLocalOn, false, null);
        Assert.False(off.LocalLockOptIn);
        Assert.False(off.CanLock(Now));
    }

    [Fact]
    public void Un_cote_allume_et_l_autre_eteint_est_detecte_pour_etre_remis_d_accord()
    {
        // ancien état : serveur allumé, choix local éteint (le verrou ne se posait jamais, sans que l'élève le sache)
        var options = new SchedulerOptions { LockEnabled = true, LocalLockOptIn = false };
        Assert.True(LockSwitch.Differs(options, storedOptIn: false, serverLockEnabled: true, pausedUntil: null));
        Assert.False(LockSwitch.Differs(LockSwitch.Follow(options, true, null), storedOptIn: true, serverLockEnabled: true, pausedUntil: null));
    }

    [Fact]
    public void La_suspension_et_la_regle_des_30_minutes_restent_a_leur_place()
    {
        var paused = LockSwitch.Follow(new SchedulerOptions(), true, Now.AddHours(2));
        Assert.True(paused.IsPaused(Now));
        Assert.False(paused.CanLock(Now));
        Assert.True(paused.CanLock(Now.AddHours(3)));
    }
}
