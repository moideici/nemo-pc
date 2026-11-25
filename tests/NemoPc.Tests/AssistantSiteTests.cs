using NemoPc.Core.Assistants;
using NemoPc.Core.Models;

namespace NemoPc.Tests;

/// <summary>Claude ou ChatGPT : pages reconnues, et demande réécrite pour ChatGPT (qui n'a pas les commandes MCP).</summary>
[Collection("ClaudePrompt")]
public class AssistantSiteTests
{
    [Fact]
    public void Claude_par_defaut_et_pages_reconnues_par_hote()
    {
        Assert.Same(AssistantSite.Claude, AssistantSite.From(null));
        Assert.Same(AssistantSite.Claude, AssistantSite.From("inconnu"));
        Assert.Same(AssistantSite.ChatGpt, AssistantSite.From("ChatGPT"));
        Assert.True(AssistantSite.ChatGpt.Owns(new Uri("https://chatgpt.com/c/123")));
        Assert.False(AssistantSite.ChatGpt.Owns(new Uri("https://chatgpt.com.evil.test/")));
        Assert.False(AssistantSite.ChatGpt.Owns(new Uri("http://chatgpt.com/")));
        Assert.True(AssistantSite.Claude.Owns(new Uri("https://claude.ai/new")));
        Assert.False(AssistantSite.Claude.Owns(null));
    }

    [Fact]
    public void Conversation_a_rouvrir_selon_l_assistant()
    {
        Assert.Equal("https://chatgpt.com/c/abc", AssistantSite.ChatGpt.ConversationUrl("https://chatgpt.com/c/abc?model=x"));
        Assert.Null(AssistantSite.ChatGpt.ConversationUrl("https://chatgpt.com/"));
        Assert.Null(AssistantSite.ChatGpt.ConversationUrl("https://claude.ai/chat/abc"));
        Assert.Equal("https://claude.ai/chat/abc", AssistantSite.Claude.ConversationUrl("https://claude.ai/chat/abc"));
        Assert.Null(AssistantSite.Claude.ConversationUrl(null));
    }

    [Fact]
    public void ChatGpt_recoit_la_ligne_de_repli_comme_consigne_sans_commande()
    {
        var prompt = ClaudeBuildPrompt.BuildCommandPromptText(BuildReason.FreeNormal, 30, DateTimeOffset.Now, "Maths");
        Assert.Equal(prompt, AssistantSite.Claude.Adapt(prompt));
        var gpt = AssistantSite.ChatGpt.Adapt(prompt);
        Assert.DoesNotContain("/nemo:nemo-prompt", gpt);
        Assert.DoesNotContain("Si la commande", gpt);
        Assert.StartsWith("Avec le connecteur Nemo : appelle prepare_full_session(", gpt);
        Assert.Contains("publish_session", gpt);
        Assert.Equal("Explique-moi les vecteurs", AssistantSite.ChatGpt.Adapt("Explique-moi les vecteurs"));
    }
}
