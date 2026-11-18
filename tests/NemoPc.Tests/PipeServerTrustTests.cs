using NemoPc.Core.Security;

namespace NemoPc.Tests;

/// <summary>L'app reconnaît le vrai surveillant même quand Windows lui interdit de lire le chemin d'un processus SYSTEM.</summary>
public class PipeServerTrustTests
{
    private const string ProgramFiles = @"C:\Program Files";
    private static readonly string Helper = HelperLocation.HelperExe(ProgramFiles);

    [Fact]
    public void Chemin_illisible_et_tube_possede_par_system_est_le_vrai_surveillant()
    {
        // Cas réel (18/11/2026) : OpenProcess refusé sur un processus SYSTEM, donc serverExe = null.
        Assert.True(HelperLocation.IsTrustedPipeServer(null, HelperLocation.LocalSystemSid, ProgramFiles));
    }

    [Fact]
    public void Chemin_illisible_et_tube_d_un_autre_proprietaire_est_refuse()
    {
        Assert.False(HelperLocation.IsTrustedPipeServer(null, "S-1-5-21-1-2-3-1001", ProgramFiles)); // un programme de l'élève
        Assert.False(HelperLocation.IsTrustedPipeServer(null, null, ProgramFiles));                  // propriétaire illisible : dans le doute, non
        Assert.False(HelperLocation.IsTrustedPipeServer(null, "", ProgramFiles));
    }

    [Fact]
    public void Chemin_lisible_doit_etre_celui_du_dossier_protege_meme_si_le_proprietaire_est_system()
    {
        Assert.True(HelperLocation.IsTrustedPipeServer(Helper, null, ProgramFiles));
        Assert.False(HelperLocation.IsTrustedPipeServer(@"C:\Users\G\Downloads\NemoPcHostsHelper.exe", HelperLocation.LocalSystemSid, ProgramFiles));
    }

    [Fact]
    public void Le_sid_system_se_compare_sans_casse()
    {
        Assert.True(HelperLocation.IsTrustedPipeServer(null, "s-1-5-18", ProgramFiles));
    }
}
