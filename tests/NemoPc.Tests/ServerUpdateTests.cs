using System.IO.Compression;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using NemoPc.Core.Api;

namespace NemoPc.Tests;

/// <summary>Mise à jour sans outil de développeur (revue du tour 2, C1) : manifeste du serveur, téléchargement vérifié, paquet, script sans gh.</summary>
public class ServerUpdateTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "nemo-pc-tests-" + Guid.NewGuid().ToString("N"));

    public ServerUpdateTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch (IOException) { }
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return Task.FromResult(respond(request));
        }
    }

    private static readonly byte[] Payload = Encoding.UTF8.GetBytes("un faux zip de Nemo PC");
    private static string Sha(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static string LatestJson(string version = "0.1.90", string? sha = null, long? size = null, string? download = null) =>
        $$"""{"platform":"pc","version":"{{version}}","sha256":"{{sha ?? Sha(Payload)}}","size":{{size ?? Payload.Length}},"minVersion":"0.1.50","notes":"Corrections.","download":"{{download ?? "/api/app/pc/download/" + version}}","status":"update"}""";

    [Fact]
    public void Le_manifeste_du_serveur_est_lu_et_verifie()
    {
        var r = ServerUpdate.Parse(LatestJson())!;
        Assert.Equal("0.1.90", r.Version);
        Assert.Equal(Sha(Payload), r.Sha256);
        Assert.Equal(Payload.Length, r.Size);
        Assert.Equal("0.1.50", r.MinVersion);
        Assert.Equal("/api/app/pc/download/0.1.90", r.DownloadPath);
    }

    [Theory]
    [InlineData("")]
    [InlineData("pas du json")]
    [InlineData("[]")]
    public void Un_manifeste_illisible_est_refuse(string json) => Assert.Null(ServerUpdate.Parse(json));

    [Fact]
    public void Un_manifeste_incoherent_est_refuse()
    {
        Assert.Null(ServerUpdate.Parse(LatestJson(sha: "zz")));
        Assert.Null(ServerUpdate.Parse(LatestJson(size: 0)));
        Assert.Null(ServerUpdate.Parse(LatestJson(size: ServerUpdate.MaxBytes + 1)));
        Assert.Null(ServerUpdate.Parse(LatestJson(version: "../x")));
        // jamais un lien vers un autre serveur ni vers une autre version que celle annoncée
        Assert.Null(ServerUpdate.Parse(LatestJson(download: "https://ailleurs.example/nemo.zip")));
        Assert.Null(ServerUpdate.Parse(LatestJson(download: "/api/app/pc/download/0.1.10")));
    }

    [Theory]
    [InlineData("0.1.80", true)]
    [InlineData("0.1.90", false)]
    [InlineData("0.1.95", false)] // jamais de retour en arrière imposé par le serveur
    [InlineData(null, true)] // build local sans version.txt
    public void Seule_une_version_plus_recente_est_installee(string? installed, bool expected) =>
        Assert.Equal(expected, ServerUpdate.IsNewer(installed, ServerUpdate.Parse(LatestJson())!));

    [Fact]
    public async Task La_derniere_version_est_demandee_avec_le_jeton_du_PC()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(LatestJson()) });
        var r = await ServerUpdate.GetLatestAsync(new HttpClient(handler), "https://nemo.test/", "nm_jeton", "0.1.80");
        Assert.Equal("0.1.90", r.Version);
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://nemo.test/api/app/pc/latest?installed=0.1.80", request.RequestUri!.ToString());
        Assert.Equal("Bearer", request.Headers.Authorization!.Scheme);
        Assert.Equal("nm_jeton", request.Headers.Authorization.Parameter);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound, true)]
    [InlineData(HttpStatusCode.ServiceUnavailable, true)]
    [InlineData(HttpStatusCode.Unauthorized, false)]
    [InlineData(HttpStatusCode.TooManyRequests, false)]
    [InlineData(HttpStatusCode.InternalServerError, false)]
    public async Task Les_refus_du_serveur_donnent_un_message_pour_l_eleve_sans_consigne_de_developpeur(HttpStatusCode status, bool unavailable)
    {
        var handler = new Handler(_ => new HttpResponseMessage(status) { Content = new StringContent("{\"error\":\"x\"}") });
        var ex = await Assert.ThrowsAsync<UpdateFailedException>(() => ServerUpdate.GetLatestAsync(new HttpClient(handler), "https://nemo.test", "nm_x", null));
        Assert.Equal(unavailable, ex.ServerUnavailable);
        Assert.DoesNotContain("gh", ex.StudentMessage.Split(' ', '«', '»', '(', ')'));
        Assert.DoesNotContain("install.ps1", ex.StudentMessage);
        Assert.DoesNotContain("PowerShell", ex.StudentMessage);
    }

    [Fact]
    public async Task Le_telechargement_verifie_taille_et_empreinte()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        var release = ServerUpdate.Parse(LatestJson())!;
        var file = Path.Combine(_dir, "ok.zip");
        await ServerUpdate.DownloadVerifiedAsync(new HttpClient(handler), "https://nemo.test", "nm_x", release, file);
        Assert.Equal(Payload, File.ReadAllBytes(file));
        var request = Assert.Single(handler.Requests);
        Assert.Equal("https://nemo.test/api/app/pc/download/0.1.90", request.RequestUri!.ToString());
        Assert.Equal("nm_x", request.Headers.Authorization!.Parameter);
    }

    [Fact]
    public async Task Un_fichier_modifie_est_refuse_et_efface()
    {
        var tampered = Payload.ToArray();
        tampered[0] ^= 1;
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(tampered) });
        var file = Path.Combine(_dir, "modifie.zip");
        var ex = await Assert.ThrowsAsync<UpdateFailedException>(() => ServerUpdate.DownloadVerifiedAsync(new HttpClient(handler), "https://nemo.test", "nm_x", ServerUpdate.Parse(LatestJson())!, file));
        Assert.Contains("SHA-256", ex.Message);
        Assert.Contains("rien n'a été installé", ex.StudentMessage);
        Assert.False(File.Exists(file));
    }

    [Fact]
    public async Task Un_fichier_tronque_ou_trop_long_est_refuse()
    {
        var release = ServerUpdate.Parse(LatestJson())!;
        await Assert.ThrowsAsync<UpdateFailedException>(() => ServerUpdate.CopyVerifiedAsync(new MemoryStream(Payload[..^1]), new MemoryStream(), release.Sha256, release.Size));
        var longer = Payload.Concat(new byte[] { 0 }).ToArray();
        var ex = await Assert.ThrowsAsync<UpdateFailedException>(() => ServerUpdate.CopyVerifiedAsync(new MemoryStream(longer), new MemoryStream(), release.Sha256, release.Size));
        Assert.Contains("plus long", ex.Message);
    }

    [Fact]
    public async Task Trop_de_telechargements_donne_un_message_clair()
    {
        var handler = new Handler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));
        var ex = await Assert.ThrowsAsync<UpdateFailedException>(() => ServerUpdate.DownloadVerifiedAsync(new HttpClient(handler), "https://nemo.test", "nm_x", ServerUpdate.Parse(LatestJson())!, Path.Combine(_dir, "x.zip")));
        Assert.Contains("demain", ex.StudentMessage);
    }

    private string MakeZip(params string[] entries)
    {
        var zip = Path.Combine(_dir, Guid.NewGuid().ToString("N") + ".zip");
        using var archive = ZipFile.Open(zip, ZipArchiveMode.Create);
        foreach (var entry in entries)
        {
            using var writer = new StreamWriter(archive.CreateEntry(entry).Open());
            writer.Write("contenu");
        }
        return zip;
    }

    [Fact]
    public void Le_paquet_extrait_contient_l_app_le_manifeste_et_le_script()
    {
        var zip = MakeZip("NemoPc.exe", "manifest.json", "scripts/install.ps1", "hosts-helper/NemoPcHostsHelper.exe");
        var dest = ServerUpdate.ExtractPackage(zip, Path.Combine(_dir, "pkg"));
        Assert.True(File.Exists(Path.Combine(dest, "scripts", "install.ps1")));
        Assert.True(File.Exists(Path.Combine(dest, "hosts-helper", "NemoPcHostsHelper.exe")));
    }

    [Fact]
    public void Un_paquet_incomplet_est_refuse()
    {
        var zip = MakeZip("NemoPc.exe", "scripts/install.ps1");
        var ex = Assert.Throws<UpdateFailedException>(() => ServerUpdate.ExtractPackage(zip, Path.Combine(_dir, "pkg")));
        Assert.Contains("manifest.json", ex.Message);
    }

    [Fact]
    public void Un_chemin_qui_sort_du_dossier_est_refuse()
    {
        var zip = MakeZip("NemoPc.exe", "manifest.json", "scripts/install.ps1", "../evade.txt");
        Assert.Throws<UpdateFailedException>(() => ServerUpdate.ExtractPackage(zip, Path.Combine(_dir, "pkg")));
        Assert.False(File.Exists(Path.Combine(_dir, "evade.txt")));
    }

    [Fact]
    public void Le_script_installe_depuis_le_paquet_sans_gh_sans_fenetre()
    {
        var args = ServerUpdate.SourceArguments(@"C:\Temp\nemo pc\pkg\scripts\install.ps1", @"C:\Temp\nemo pc\pkg\", @"C:\Users\Léa's\Nemo\");
        Assert.Contains("-WindowStyle Hidden", args);
        Assert.Contains("-Silent", args);
        Assert.Contains(@"-Source 'C:\Temp\nemo pc\pkg'", args);
        Assert.Contains(@"-InstallDir 'C:\Users\Léa''s\Nemo'", args);
    }

    private static string RepoFile(params string[] parts)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "NemoPc.sln"))) dir = Path.GetDirectoryName(dir);
        return File.ReadAllText(Path.Combine([dir!, .. parts]));
    }

    [Fact]
    public void Install_ps1_accepte_un_paquet_sans_gh_et_le_reverifie()
    {
        var script = RepoFile("scripts", "install.ps1");
        Assert.Contains("[string]$Source", script);
        // -Source saute gh mais PAS la vérification fichier par fichier
        var sourceBranch = script.IndexOf("if ($Source)", StringComparison.Ordinal);
        var ghCheck = script.IndexOf("Get-Command gh", StringComparison.Ordinal);
        var manifestCheck = script.IndexOf("$manifest = Test-Manifest $download", StringComparison.Ordinal);
        Assert.True(sourceBranch > 0 && sourceBranch < ghCheck && ghCheck < manifestCheck);
    }

    [Fact]
    public void La_CI_publie_main_avec_un_jeton_limite_a_l_etape_d_envoi()
    {
        var ci = RepoFile(".github", "workflows", "pc-build.yml");
        Assert.Contains("nemo-releases", ci);
        Assert.Contains("refs/heads/main", ci);
        // le jeton Cloudflare n'apparaît que dans l'étape d'envoi (une seule fois en dehors des commentaires)
        var uses = ci.Split('\n').Where(l => !l.TrimStart().StartsWith('#')).Count(l => l.Contains("secrets.CLOUDFLARE_API_TOKEN"));
        Assert.Equal(2, uses); // l'étape « secret présent ? » (booléen seulement) et l'étape d'envoi
        // toutes les actions épinglées par commit
        foreach (var line in ci.Split('\n').Where(l => l.Contains("uses:")))
            Assert.Matches(@"@[0-9a-f]{40}", line);
    }
}
