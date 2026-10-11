using NemoPc.Core.Assistants;
using NemoPc.Core.Storage;

namespace NemoPc.Tests;

/// <summary>« Ajouter Nemo à ChatGPT » : adresse du connecteur, préambule du script, enchaînement des pages, messages.</summary>
public class ChatGptConnectorTests
{
    private static readonly AppConfig Config = new("https://nemo.example", "nm_a+b/c");

    [Fact]
    public void Adresse_du_connecteur_avec_le_jeton_du_profil_echappe()
    {
        Assert.Equal("https://nemo.example/mcp?key=nm_a%2Bb%2Fc", ChatGptConnector.McpUrl(Config));
        Assert.Equal("https://nemo.example/static/chatgpt-connecteur.js", ChatGptConnector.ScriptUrl(Config));
    }

    [Fact]
    public void Preambule_en_json_jamais_colle_tel_quel()
    {
        var prelude = ChatGptConnector.Prelude(new AppConfig("https://nemo.example", "nm_x\"</script>"));
        Assert.StartsWith("window.__nemoGptSetup = {", prelude);
        Assert.DoesNotContain("\"</script>", prelude);
        Assert.Contains("window.chrome.webview.postMessage(json)", prelude);
    }

    [Theory]
    [InlineData("https://chatgpt.com/plugins", 0, ChatGptConnector.PageAction.RunScript)]
    [InlineData("https://chatgpt.com/", 0, ChatGptConnector.PageAction.GoToPlugins)]
    [InlineData("https://chatgpt.com/", 3, ChatGptConnector.PageAction.Wait)]
    [InlineData("https://chatgpt.com/auth/login", 0, ChatGptConnector.PageAction.Wait)]
    [InlineData("https://auth.openai.com/log-in", 0, ChatGptConnector.PageAction.Wait)]
    [InlineData("https://accounts.google.com/", 0, ChatGptConnector.PageAction.Wait)]
    [InlineData(null, 0, ChatGptConnector.PageAction.Wait)]
    public void Quoi_faire_a_chaque_page(string? url, int redirects, ChatGptConnector.PageAction expected)
    {
        Assert.Equal(expected, ChatGptConnector.OnPageLoaded(url, redirects));
    }

    [Fact]
    public void Messages_du_script()
    {
        Assert.Equal<(string, string)?>(("done", "Nemo est ajouté à ChatGPT."), ChatGptConnector.ParseReport("{\"type\":\"gptSetup\",\"state\":\"done\",\"message\":\"Nemo est ajouté à ChatGPT.\"}"));
        Assert.Null(ChatGptConnector.ParseReport("{\"type\":\"answer\"}"));
        Assert.Null(ChatGptConnector.ParseReport("pas du json"));
        Assert.Null(ChatGptConnector.ParseReport(null));
    }
}
