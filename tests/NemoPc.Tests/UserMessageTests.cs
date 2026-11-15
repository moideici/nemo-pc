using System.Net.Http;
using NemoPc.Core.Api;

namespace NemoPc.Tests;

/// <summary>Revue du tour 2 (M3) : l'élève ne voit jamais un message d'exception brut ni un code HTTP.</summary>
public class UserMessageTests
{
    [Fact]
    public void Chaque_famille_d_erreur_a_sa_phrase()
    {
        Assert.Equal(UserMessage.Unlinked, UserMessage.From(new NemoApiException(401, "Unauthorized")));
        Assert.Equal(UserMessage.Offline, UserMessage.From(new NemoApiException(0, "Serveur injoignable : No such host is known.")));
        Assert.Equal(UserMessage.ServerDown, UserMessage.From(new NemoApiException(502, "Bad Gateway")));
        Assert.Equal(UserMessage.Offline, UserMessage.From(new HttpRequestException("No connection could be made")));
        Assert.Equal(UserMessage.Offline, UserMessage.From(new TaskCanceledException("The operation has timed out.")));
        Assert.Equal(UserMessage.Denied, UserMessage.From(new UnauthorizedAccessException("Access is denied.")));
        Assert.Equal(UserMessage.FileProblem, UserMessage.From(new IOException("The process cannot access the file")));
        Assert.Equal(UserMessage.Offline, UserMessage.From(new InvalidOperationException("x", new HttpRequestException("y"))));
        Assert.Equal(UserMessage.Unknown, UserMessage.From(new InvalidOperationException("Sequence contains no elements")));
    }

    [Fact]
    public void Une_phrase_du_serveur_ecrite_pour_l_eleve_est_gardee_mais_pas_le_jargon()
    {
        Assert.Equal("Code inconnu ou expiré.", UserMessage.From(new NemoApiException(404, "Code inconnu ou expiré.")));
        Assert.Equal(UserMessage.Unknown, UserMessage.From(new NemoApiException(400, "Erreur 400.")));
        Assert.Equal(UserMessage.Unknown, UserMessage.From(new NemoApiException(409, "réponse sans « allowed »")));
    }

    [Fact]
    public void Ce_qui_a_echoue_puis_la_phrase()
    {
        var text = UserMessage.Sentence("Impossible de préparer la révision : ", new HttpRequestException("boom"));
        Assert.Equal("Impossible de préparer la révision. " + UserMessage.Offline, text);
        Assert.DoesNotContain("boom", text);
    }
}
