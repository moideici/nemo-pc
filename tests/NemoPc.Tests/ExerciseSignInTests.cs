using NemoPc.Core.Locking;

namespace NemoPc.Tests;

/// <summary>Séance du verrou ouverte connectée (nemo-https, tour 3, C2) : le jeton seulement vers une page d'exercice du serveur Nemo.</summary>
public class ExerciseSignInTests
{
    private const string Server = "https://nemo.test";
    private const string Token = "nm_jeton/+=";

    [Fact]
    public void Page_d_exercice_du_serveur_ouverte_avec_le_jeton_encode()
    {
        Assert.Equal("https://nemo.test/exercise/1c04d0aa3d584e94?key=nm_jeton%2F%2B%3D", ExerciseSignIn.WithKey("https://nemo.test/exercise/1c04d0aa3d584e94", Server, Token));
        Assert.Equal("https://nemo.test/exercise/1c04d0aa3d584e94?step=2&key=nm_jeton%2F%2B%3D", ExerciseSignIn.WithKey("https://nemo.test/exercise/1c04d0aa3d584e94?step=2", Server, Token));
        Assert.StartsWith("https://nemo.test/fiche/", ExerciseSignIn.WithKey("https://nemo.test/fiche/1c04d0aa3d584e94", Server, Token));
    }

    [Theory]
    [InlineData("https://nemo.test.evil.test/exercise/1c04d0aa3d584e94")]
    [InlineData("http://nemo.test/exercise/1c04d0aa3d584e94")]
    [InlineData("https://nemo.test:444/exercise/1c04d0aa3d584e94")]
    [InlineData("https://nemo.test/static/clawd/waiting")]
    [InlineData("https://claude.ai/new")]
    [InlineData("https://nemo.test/exercise/1c04d0aa3d584e94?key=deja")]
    [InlineData("pas une adresse")]
    public void Jamais_le_jeton_ailleurs_ni_deux_fois(string url)
    {
        Assert.Same(url, ExerciseSignIn.WithKey(url, Server, Token));
    }

    [Fact]
    public void Sans_jeton_ni_serveur_rien_ne_change()
    {
        const string url = "https://nemo.test/exercise/1c04d0aa3d584e94";
        Assert.Same(url, ExerciseSignIn.WithKey(url, Server, null));
        Assert.Same(url, ExerciseSignIn.WithKey(url, null, Token));
    }
}
