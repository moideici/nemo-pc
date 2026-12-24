using NemoPc.Core.Api;

namespace NemoPc.Tests;

public class SilentUpdateTests
{
    [Fact]
    public void La_mise_a_jour_silencieuse_n_ouvre_aucune_fenetre_et_ne_pose_aucune_question()
    {
        var args = SelfUpdate.SilentArguments(@"C:\Temp\nemo pc\install.ps1", @"C:\Users\Léa's\Nemo\");
        Assert.Contains("-WindowStyle Hidden", args);
        Assert.Contains("-Silent", args);
        Assert.Contains(@"-File ""C:\Temp\nemo pc\install.ps1""", args);
        Assert.Contains(@"-InstallDir ""C:\Users\Léa's\Nemo""", args); // séparateur final retiré
        Assert.DoesNotContain("Read-Host", args);
    }

    /// <summary>La ligne de commande est donnée à un vrai powershell.exe, avec un faux script : des apostrophes autour de -File l'empêchaient de démarrer.</summary>
    [Fact]
    public void PowerShell_lance_bien_le_script_avec_ces_arguments()
    {
        if (!OperatingSystem.IsWindows()) return;
        var dir = Directory.CreateTempSubdirectory("nemo maj l'essai ").FullName;
        try
        {
            var script = Path.Combine(dir, "install.ps1");
            File.WriteAllText(script, "param([string]$InstallDir,[string]$Source,[switch]$Silent)\n" +
                "Set-Content -LiteralPath (Join-Path $PSScriptRoot 'recu.txt') -Value @($InstallDir, $Source, $Silent) -Encoding UTF8\n");
            var args = ServerUpdate.SourceArguments(script, Path.Combine(dir, "pkg"), Path.Combine(dir, "Nemo") + Path.DirectorySeparatorChar);
            using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("powershell.exe", args) { UseShellExecute = false, CreateNoWindow = true })!;
            Assert.True(process.WaitForExit(60_000));
            Assert.Equal(0, process.ExitCode);
            Assert.Equal(new[] { Path.Combine(dir, "Nemo"), Path.Combine(dir, "pkg"), "True" }, File.ReadAllLines(Path.Combine(dir, "recu.txt")));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }

    [Fact]
    public void Le_resultat_reussi_annonce_la_version()
    {
        var r = UpdateResult.Parse("{\"ok\":true,\"message\":\"Nemo PC est à jour.\",\"version\":\"0.1.61 abcdef0\",\"at\":\"2026-11-05T10:00:00\"}")!;
        Assert.True(r.Ok);
        Assert.Equal("Nemo PC est à jour", r.Title);
        Assert.Equal("Version 0.1.61 installée.", r.Text);
    }

    [Fact]
    public void Le_retour_en_arriere_dit_pourquoi()
    {
        var r = UpdateResult.Parse("{\"ok\":false,\"message\":\"La nouvelle version n'a pas démarré (arrêt dans les 25 secondes) : l'ancienne a été remise en place.\",\"version\":\"0.1.61\"}")!;
        Assert.False(r.Ok);
        Assert.Equal("Mise à jour annulée", r.Title);
        Assert.Contains("remise en place", r.Text);
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("[]")]
    [InlineData("{\"message\":\"sans ok\"}")]
    public void Un_fichier_illisible_ne_donne_rien_sans_exception(string json) => Assert.Null(UpdateResult.Parse(json));

    [Fact]
    public void Un_fichier_ecrit_par_PowerShell_avec_BOM_est_lu() =>
        Assert.True(UpdateResult.Parse("\uFEFF{\"ok\":true,\"message\":\"\",\"version\":\"\"}")!.Ok);
}
