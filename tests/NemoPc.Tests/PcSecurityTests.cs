using System.Text;
using System.Xml.Linq;
using NemoPc.Core.Focus;
using NemoPc.Core.Security;
using NemoPc.Core.Startup;

namespace NemoPc.Tests;

/// <summary>Sécurité du PC (revue du 15/11/2026, C1, C2, M10) : domaines du fichier hosts, réécriture de hosts, canal avec le
/// surveillant élevé, emplacement protégé, manifeste d'intégrité, tâche SYSTEM, options de développement, processus protégés.</summary>
public class HostsDomainsTests
{
    [Theory]
    [InlineData("youtube.com", "youtube.com")]
    [InlineData("  WWW.YouTube.COM  ", "www.youtube.com")]
    [InlineData("m.youtube.com.", "m.youtube.com")]
    [InlineData("a-b.c-d.fr", "a-b.c-d.fr")]
    [InlineData("xn--bcher-kva.example", "xn--bcher-kva.example")]
    [InlineData("bücher.example", "xn--bcher-kva.example")]
    [InlineData("例え.jp", "xn--r8jz45g.jp")]
    public void Un_nom_d_hote_valide_est_normalise(string raw, string expected) => Assert.Equal(expected, HostsDomains.Normalize(raw));

    [Theory]
    [InlineData("youtube.com\n1.2.3.4 banque.fr")]
    [InlineData("youtube.com\r\n1.2.3.4 banque.fr")]
    [InlineData("youtube.com 1.2.3.4")]
    [InlineData("youtube.com\tbanque.fr")]
    [InlineData("youtube.com#commentaire")]
    [InlineData("# NEMO-FOCUS-END")]
    [InlineData("you\u0000tube.com")]
    [InlineData("you\u2028tube.com")]
    [InlineData("you\u200btube.com")]
    [InlineData("1.2.3.4")]
    [InlineData("::1")]
    [InlineData("localhost")]
    [InlineData("evil.localhost")]
    [InlineData("intranet")]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData(null)]
    [InlineData("-youtube.com")]
    [InlineData("youtube-.com")]
    [InlineData("you..tube.com")]
    [InlineData(".youtube.com")]
    [InlineData("you_tube.com")]
    [InlineData("youtube.c")]
    [InlineData("youtube.123")]
    [InlineData("http://youtube.com")]
    [InlineData("youtube.com/watch")]
    [InlineData("*.youtube.com")]
    [InlineData("youtube.com:443")]
    public void Tout_ce_qui_n_est_pas_un_nom_d_hote_est_refuse(string? raw) => Assert.Null(HostsDomains.Normalize(raw));

    [Fact]
    public void Les_longueurs_sont_plafonnees()
    {
        Assert.Null(HostsDomains.Normalize(new string('a', 64) + ".com")); // étiquette > 63
        Assert.NotNull(HostsDomains.Normalize(new string('a', 63) + ".com"));
        var long254 = string.Join('.', Enumerable.Repeat(new string('a', 62), 4)) + ".com"; // 4*63 + 4 = 256
        Assert.Null(HostsDomains.Normalize(long254));
    }

    [Fact]
    public void Sanitize_dedoublonne_plafonne_et_ne_recopie_jamais_une_valeur_brute_dangereuse()
    {
        var (accepted, rejected) = HostsDomains.Sanitize(["youtube.com", "YOUTUBE.com", "x.com\n1.2.3.4 banque.fr", "tiktok.com"]);
        Assert.Equal(["youtube.com", "tiktok.com"], accepted);
        var bad = Assert.Single(rejected);
        Assert.DoesNotContain('\n', bad);

        var many = Enumerable.Range(0, HostsDomains.MaxDomains + 50).Select(i => $"site{i}.com");
        Assert.Equal(HostsDomains.MaxDomains, HostsDomains.Sanitize(many).Accepted.Count);
    }
}

public class HostsFileTests
{
    private static readonly string[] Existing = ["# hosts Windows", "127.0.0.1 monprojet.test", ""];

    [Fact]
    public void Le_bloc_Nemo_est_ajoute_sans_toucher_au_reste()
    {
        var lines = HostsFile.Rewrite(Existing, ["youtube.com", "tiktok.com"]);
        Assert.Equal([.. Existing, HostsFile.StartMarker, "127.0.0.1 youtube.com", "127.0.0.1 tiktok.com", HostsFile.EndMarker], lines);
    }

    [Fact]
    public void Une_liste_vide_retire_le_bloc_et_rien_d_autre()
    {
        var blocked = HostsFile.Rewrite(Existing, ["youtube.com"]);
        Assert.Equal(Existing, HostsFile.Rewrite(blocked, []));
    }

    [Fact]
    public void Un_domaine_injecte_n_est_jamais_ecrit_meme_si_l_appelant_ne_l_a_pas_filtre()
    {
        var lines = HostsFile.Rewrite([], ["youtube.com\n1.2.3.4 banque.fr", "ok.fr"]);
        Assert.Equal([HostsFile.StartMarker, "127.0.0.1 ok.fr", HostsFile.EndMarker], lines);
        Assert.DoesNotContain(lines, l => l.Contains("banque"));
    }

    [Fact]
    public void Une_ligne_injectee_par_une_ancienne_version_dans_le_bloc_est_nettoyee()
    {
        string[] old = ["# hosts", HostsFile.StartMarker, "127.0.0.1 youtube.com", "1.2.3.4 banque.fr", HostsFile.EndMarker];
        Assert.Equal(["# hosts"], HostsFile.Rewrite(old, []));
    }

    [Fact]
    public void Des_blocs_dupliques_ou_un_bloc_ouvert_sont_retires_sans_perdre_les_lignes_de_l_utilisateur()
    {
        string[] messy =
        [
            HostsFile.StartMarker, "127.0.0.1 a.com", HostsFile.EndMarker,
            "10.0.0.5 nas.maison",
            HostsFile.StartMarker, "127.0.0.1 b.com", HostsFile.EndMarker,
            HostsFile.StartMarker, "127.0.0.1 c.com", "192.168.1.2 imprimante.maison",
        ];
        Assert.Equal(["10.0.0.5 nas.maison", "192.168.1.2 imprimante.maison"], HostsFile.WithoutNemoBlocks(messy));
    }
}

public class HostsHelperProtocolTests
{
    private static HostsHelperProtocol.Request? Parse(string text)
    {
        var bytes = Encoding.UTF8.GetBytes(text);
        return HostsHelperProtocol.ParseRequest(bytes, bytes.Length);
    }

    [Fact]
    public void Aller_retour_d_une_demande()
    {
        var request = Parse(HostsHelperProtocol.ApplyRequest(["youtube.com"]));
        Assert.NotNull(request);
        Assert.Equal("apply", request.Op);
        Assert.Equal(["youtube.com"], request.Domains);
        Assert.Equal("ping", Parse(HostsHelperProtocol.PingRequest())!.Op);
    }

    [Theory]
    [InlineData("")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("pas du json")]
    [InlineData("{\"v\":2,\"op\":\"apply\",\"domains\":[]}")]
    [InlineData("{\"v\":1,\"op\":\"stop\"}")]
    [InlineData("{\"v\":1,\"op\":\"apply\"}")]
    [InlineData("{\"v\":1,\"op\":\"apply\",\"domains\":[[[[[\"x\"]]]]]}")]
    public void Une_demande_mal_formee_ou_inconnue_est_refusee(string text) => Assert.Null(Parse(text));

    [Fact]
    public void Une_demande_trop_grosse_est_refusee_sans_etre_lue()
    {
        var huge = new byte[HostsHelperProtocol.MaxRequestBytes + 1];
        Assert.Null(HostsHelperProtocol.ParseRequest(huge, huge.Length));
    }
}

public class HelperLocationTests
{
    private const string Pf = @"C:\Program Files";

    [Fact]
    public void Le_surveillant_vit_dans_Program_Files()
    {
        Assert.Equal(@"C:\Program Files\NemoPc\HostsHelper\NemoPcHostsHelper.exe", HelperLocation.HelperExe(Pf));
        Assert.True(HelperLocation.IsProtectedHelperExe(@"c:\program files\nemopc\hostshelper\NemoPcHostsHelper.exe", Pf));
    }

    [Theory]
    [InlineData(@"C:\Users\eleve\AppData\Local\Programs\NemoPc\hosts-helper\NemoPcHostsHelper.exe")]
    [InlineData(@"C:\Program Files\NemoPc\HostsHelper\..\..\..\Users\eleve\NemoPcHostsHelper.exe")]
    [InlineData(@"C:\Program Files\NemoPcX\HostsHelper\NemoPcHostsHelper.exe")]
    [InlineData(@"C:\Program Files\NemoPc\HostsHelper\NemoPc.exe")]
    [InlineData("")]
    [InlineData(null)]
    public void Un_surveillant_hors_du_dossier_protege_n_est_pas_reconnu(string? path) =>
        Assert.False(HelperLocation.IsProtectedHelperExe(path, Pf));

    [Theory]
    [InlineData(@"C:\Program Files\NemoPc\HostsHelper\a.dll", true)]
    [InlineData(@"C:\Program Files\NemoPc", false)]
    [InlineData(@"C:\Program Files\NemoPcEvil\a.dll", false)]
    [InlineData(@"C:\Program Files\NemoPc\..\Autre\a.dll", false)]
    public void IsUnder_ne_se_contente_pas_d_un_prefixe(string path, bool expected) =>
        Assert.Equal(expected, HelperLocation.IsUnder(path, @"C:\Program Files\NemoPc"));

    [Theory]
    [InlineData("NemoPcHostsHelper.dll", true)]
    [InlineData("fr/NemoPc.Core.resources.dll", true)]
    [InlineData("../evil.dll", false)]
    [InlineData("a/../../evil.dll", false)]
    [InlineData(@"C:\evil.dll", false)]
    [InlineData("/evil.dll", false)]
    [InlineData("a.dll:flux", false)]
    [InlineData("", false)]
    [InlineData("a/./b.dll", false)]
    public void Chemins_relatifs_du_manifeste(string relative, bool expected) => Assert.Equal(expected, HelperLocation.IsSafeRelativePath(relative));

    [Theory]
    [InlineData("S-1-5-21-1004336348-1177238915-682003330-1001", true)]
    [InlineData("S-1-5-18", false)]
    [InlineData("S-1-1-0", false)]
    [InlineData("S-1-5-21-1-2-3-1001 --serve", false)]
    [InlineData(null, false)]
    public void Seul_un_compte_utilisateur_ordinaire_est_accepte(string? sid, bool expected) => Assert.Equal(expected, HelperLocation.IsUserSid(sid));
}

public class HelperManifestTests
{
    private static readonly byte[] Exe = Encoding.UTF8.GetBytes("exe");
    private static readonly byte[] Dll = Encoding.UTF8.GetBytes("dll");

    private static string ManifestJson(string exeHash) => $$"""
        { "files": {
            "NemoPc.exe": "{{HelperManifest.Sha256("ui"u8)}}",
            "hosts-helper/NemoPcHostsHelper.exe": "{{exeHash}}",
            "hosts-helper/NemoPcHostsHelper.dll": "{{HelperManifest.Sha256(Dll)}}"
        } }
        """;

    [Fact]
    public void Les_fichiers_du_surveillant_identiques_au_manifeste_passent()
    {
        var manifest = HelperManifest.Parse(ManifestJson(HelperManifest.Sha256(Exe)))!;
        var expected = manifest.HelperFiles();
        Assert.Equal(2, expected.Count);
        Assert.Empty(HelperManifest.Verify(expected, new Dictionary<string, byte[]> { ["NemoPcHostsHelper.exe"] = Exe, ["NemoPcHostsHelper.dll"] = Dll }));
    }

    [Fact]
    public void Un_fichier_modifie_manquant_ou_en_trop_est_refuse()
    {
        var expected = HelperManifest.Parse(ManifestJson(HelperManifest.Sha256(Exe)))!.HelperFiles();
        Assert.Contains(HelperManifest.Verify(expected, new Dictionary<string, byte[]> { ["NemoPcHostsHelper.exe"] = "autre"u8.ToArray(), ["NemoPcHostsHelper.dll"] = Dll }), p => p.Contains("empreinte"));
        Assert.Contains(HelperManifest.Verify(expected, new Dictionary<string, byte[]> { ["NemoPcHostsHelper.exe"] = Exe }), p => p.Contains("manquant"));
        Assert.Contains(HelperManifest.Verify(expected, new Dictionary<string, byte[]> { ["NemoPcHostsHelper.exe"] = Exe, ["NemoPcHostsHelper.dll"] = Dll, ["version.dll"] = Dll }), p => p.Contains("inattendu"));
        Assert.NotEmpty(HelperManifest.Verify(new Dictionary<string, string>(), new Dictionary<string, byte[]>()));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"files\":{}}")]
    [InlineData("{\"files\":{\"../x.dll\":\"0000000000000000000000000000000000000000000000000000000000000000\"}}")]
    [InlineData("{\"files\":{\"x.dll\":\"pas-une-empreinte\"}}")]
    [InlineData("{\"files\":{\"x.dll\":12}}")]
    [InlineData("pas du json")]
    public void Un_manifeste_douteux_est_refuse_en_entier(string json) => Assert.Null(HelperManifest.Parse(json));
}

public class HelperTaskTests
{
    [Fact]
    public void La_tache_tourne_sous_SYSTEM_avec_l_exe_protege_et_un_argument_fixe()
    {
        var exe = HelperLocation.HelperExe(@"C:\Program Files");
        var xml = XDocument.Parse(HelperTask.Xml(exe).Trim());
        XNamespace ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
        Assert.Equal("S-1-5-18", xml.Descendants(ns + "UserId").Single().Value);
        Assert.Empty(xml.Descendants(ns + "LogonType")); // pas de jeton interactif de l'élève
        Assert.Equal(exe, xml.Descendants(ns + "Command").Single().Value);
        Assert.Equal("--serve", xml.Descendants(ns + "Arguments").Single().Value);
        Assert.Equal("PT0S", xml.Descendants(ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("false", xml.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Single(xml.Descendants(ns + "BootTrigger"));
    }
}

public class DevFlagsTests
{
    [Fact]
    public void En_Release_les_options_de_developpement_et_leurs_valeurs_disparaissent()
    {
        string[] args = ["--tray", "--dev", "--test-lock", "60", "--test-url", "https://x", "--self-complete", "100", "--TEST-FREE=30", "--preview", "home", "--test-prewarm", "--cache-reserve", "https://y", "--test-limits", "app:1:notepad.exe"];
        Assert.Equal(["--tray"], DevFlags.Filter(args, allowed: false));
    }

    [Fact]
    public void En_Debug_tout_reste()
    {
        string[] args = ["--dev", "--test-lock", "60"];
        Assert.Equal(args, DevFlags.Filter(args, allowed: true));
    }

    [Fact]
    public void Les_variables_de_developpement_sont_ignorees_en_Release()
    {
        string? Read(string _) => "valeur";
        Assert.Null(DevFlags.Environment("NEMO_PC_TOKEN", allowed: false, Read));
        Assert.Null(DevFlags.Environment("NEMO_PC_URL", allowed: false, Read));
        Assert.Equal("valeur", DevFlags.Environment("NEMO_PC_TOKEN", allowed: true, Read));
        Assert.Equal("valeur", DevFlags.Environment("NEMO_THEME", allowed: false, Read)); // pas une option de développement
    }
}

public class CriticalProcessesTests
{
    private const string Win = @"C:\Windows";

    [Theory]
    [InlineData("osk")]
    [InlineData("Magnify.exe")]
    [InlineData("Narrator")]
    [InlineData("lsass")]
    [InlineData("explorer")]
    [InlineData("NemoPcHostsHelper")]
    public void Systeme_et_accessibilite_proteges_par_leur_nom(string name) =>
        Assert.True(CriticalProcesses.IsProtected(name, null, 1, 1, Win));

    [Fact]
    public void Tout_ce_qui_tourne_depuis_le_dossier_Windows_ou_hors_de_la_session_est_protege()
    {
        Assert.True(CriticalProcesses.IsProtected("inconnu", @"C:\Windows\System32\inconnu.exe", 1, 1, Win));
        Assert.True(CriticalProcesses.IsProtected("jeu", @"D:\Jeux\jeu.exe", 0, 1, Win)); // services
        Assert.True(CriticalProcesses.IsProtected("jeu", @"D:\Jeux\jeu.exe", 2, 1, Win)); // autre utilisateur
        Assert.False(CriticalProcesses.IsProtected("jeu", @"D:\Jeux\jeu.exe", 1, 1, Win));
        Assert.False(CriticalProcesses.IsProtected("jeu", @"C:\WindowsApps\jeu.exe", 1, 1, Win)); // préfixe seulement
    }

    [Fact]
    public void La_surveillance_des_programmes_lourds_ne_ferme_jamais_un_processus_protege()
    {
        var policy = new HogPolicy(heavySamples: 1, currentSession: 1, windowsDir: Win);
        ProcSample[] samples =
        [
            new(1, "inconnu", @"C:\Windows\System32\inconnu.exe", true, 99, 1),
            new(2, "cs2", @"D:\SteamLibrary\steamapps\common\cs2\cs2.exe", true, 99, 0),
            new(3, "osk", null, true, 99, 1),
            new(4, "cs2", @"D:\SteamLibrary\steamapps\common\cs2\cs2.exe", true, 99, 1),
        ];
        var verdict = Assert.Single(policy.Evaluate(samples));
        Assert.Equal(4, verdict.Pid);
    }
}

public class LocalServerAccessTests
{
    private const string Server = "https://nemo.moideici.tech";

    [Theory]
    [InlineData("/blocklist", null, true)]
    [InlineData("/blocklist", "moz-extension://1234-abcd", true)]
    [InlineData("/blocklist", "https://nemo.moideici.tech", true)]
    [InlineData("/blocklist", "https://site-quelconque.example", false)]
    [InlineData("/blocklist", "null", false)]
    [InlineData("/ping", "https://nemo.moideici.tech", true)]
    [InlineData("/ping", "https://nemo.moideici.tech.evil.example", false)]
    [InlineData("/open", "https://nemo.moideici.tech", true)]
    [InlineData("/open", null, false)]
    [InlineData("/open", "moz-extension://1234", false)]
    [InlineData("/autre", null, false)]
    public void Seuls_le_site_Nemo_l_extension_et_les_programmes_locaux_lisent_le_serveur(string path, string? origin, bool allowed) =>
        Assert.Equal(allowed, LocalServerAccess.MayRead(path, origin, Server));

    [Fact]
    public void Plus_jamais_d_etoile_en_CORS()
    {
        Assert.Equal(Server, LocalServerAccess.CorsOrigin(Server, Server));
        Assert.Null(LocalServerAccess.CorsOrigin("https://site-quelconque.example", Server));
        Assert.Null(LocalServerAccess.CorsOrigin(null, Server));
    }

    [Theory]
    [InlineData("127.0.0.1:58734", true)]
    [InlineData("localhost:58734", true)]
    [InlineData("attaquant.example:58734", false)]
    [InlineData(null, false)]
    public void Host_local_exige(string? host, bool expected) => Assert.Equal(expected, LocalServerAccess.IsLocalHost(host, 58734));
}

public class ReleaseEnvironmentTests
{
    [Fact]
    public void Les_variables_WebView2_sont_reperees_pour_etre_retirees()
    {
        var names = DevFlags.WebView2Overrides(["PATH", "WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "webview2_user_data_folder", "NEMO_THEME"]);
        Assert.Equal(["WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS", "webview2_user_data_folder"], names);
    }

    [Fact]
    public void Le_dossier_de_donnees_ne_se_redirige_pas_en_Release() =>
        Assert.Null(DevFlags.Environment("NEMO_PC_DATA", allowed: false, _ => @"C:\jetable"));
}

/// <summary>Revue sécurité tour 3 (M4) : l'empreinte des fichiers du surveillant, gravée dans NemoPc.exe par la CI et contrôlée avant l'invite UAC.</summary>
public class HelperDigestTests
{
    [Fact]
    public void Meme_calcul_que_la_CI_et_install_ps1()
    {
        // Vecteur calculé par le code PowerShell d'install.ps1 (et de pc-build.yml) sur ces mêmes empreintes : les trois calculs doivent coïncider.
        var digest = HelperDigest.FromHashes(new Dictionary<string, string>
        {
            ["NemoPcHostsHelper.exe"] = "BB11", ["NemoPcHostsHelper.dll"] = "cc22", ["sub/X.json"] = "dd33"
        });
        Assert.Equal("2adbea5694f8480a86cd9175880959e7b68ba4c8c960feaf7d26b26e73aa4343", digest);
        Assert.Equal(digest, HelperDigest.FromHashes(new Dictionary<string, string>
        {
            [@"sub\x.json"] = "DD33", ["nemopchostshelper.dll"] = "CC22", ["NemoPcHostsHelper.exe"] = "bb11"
        }));
    }

    [Fact]
    public void Un_fichier_change_change_l_empreinte()
    {
        var files = new Dictionary<string, byte[]> { ["NemoPcHostsHelper.exe"] = [1, 2, 3], ["NemoPcHostsHelper.dll"] = [4] };
        var before = HelperDigest.Compute(files);
        files["NemoPcHostsHelper.dll"] = [5];
        Assert.NotEqual(before, HelperDigest.Compute(files));
        files["NemoPcHostsHelper.dll"] = [4];
        files["en-trop.dll"] = [];
        Assert.NotEqual(before, HelperDigest.Compute(files));
    }

    [Fact]
    public void Pas_d_invite_UAC_pour_un_surveillant_different_ou_un_build_livre_sans_empreinte()
    {
        Assert.True(HelperDigest.Decide("ABC", "abc", releaseBuild: true).Allowed);
        Assert.False(HelperDigest.Decide("abc", "abd", releaseBuild: true).Allowed);
        Assert.False(HelperDigest.Decide(null, "abc", releaseBuild: true).Allowed);
        Assert.True(HelperDigest.Decide("", "abc", releaseBuild: false).Allowed); // build local de développement
    }

    [Fact]
    public void Lecture_en_memoire_du_dossier_du_surveillant()
    {
        using var dir = new TempDir();
        var helper = Path.Combine(dir.Path, "hosts-helper");
        Directory.CreateDirectory(Path.Combine(helper, "sub"));
        File.WriteAllBytes(Path.Combine(helper, "NemoPcHostsHelper.exe"), [1]);
        File.WriteAllBytes(Path.Combine(helper, "sub", "a.json"), [2]);
        var files = HelperDigest.ReadFolder(helper);
        Assert.Equal(["NemoPcHostsHelper.exe", "sub/a.json"], files.Keys.OrderBy(k => k, StringComparer.Ordinal));
    }

    [Fact]
    public void La_CI_grave_l_empreinte_apres_avoir_publie_le_surveillant()
    {
        var root = TestPaths.RepoRoot();
        var yml = File.ReadAllText(Path.Combine(root, ".github", "workflows", "pc-build.yml"));
        var helper = yml.IndexOf("dotnet publish src/NemoPc.HostsHelper", StringComparison.Ordinal);
        var app = yml.IndexOf("dotnet publish src/NemoPc/NemoPc.csproj", StringComparison.Ordinal);
        Assert.True(helper > 0 && app > helper, "le surveillant est publié AVANT l'app");
        Assert.Contains("-p:NemoHelperDigest=$helperDigest", yml);
        Assert.Contains("--expect-digest $helperDigest", File.ReadAllText(Path.Combine(root, "scripts", "install.ps1")));
        Assert.Contains("NemoHelperDigest", File.ReadAllText(Path.Combine(root, "src", "NemoPc", "NemoPc.csproj")));
    }
}
