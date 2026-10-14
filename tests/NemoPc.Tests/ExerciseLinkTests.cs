using NemoPc.Core.Assistants;

namespace NemoPc.Tests;

public class ExerciseLinkTests
{
    [Theory]
    [InlineData("https://nemo.test/exercise/1c04d0aa3d584e94", true)]
    [InlineData("https://nemo.test/fiche/1c04d0aa3d584e94?key=example#part", true)]
    [InlineData("https://nemo.test.evil.test/exercise/1c04d0aa3d584e94", false)]
    [InlineData("https://nemo.test:444/exercise/1c04d0aa3d584e94", false)]
    [InlineData("http://nemo.test/exercise/1c04d0aa3d584e94", false)]
    [InlineData("https://user@nemo.test/exercise/1c04d0aa3d584e94", false)]
    [InlineData("https://nemo.test/planning", false)]
    [InlineData("https://nemo.test/exercise/not-an-id", false)]
    [InlineData("https://nemo.test/exercise/1c04d0aa3d584e94/extra", false)]
    [InlineData("javascript:alert(1)", false)]
    [InlineData(null, false)]
    public void Only_exercise_links_on_configured_server_are_allowed(string? url, bool expected) =>
        Assert.Equal(expected, ExerciseLink.IsTrusted(url, "https://nemo.test"));

    [Fact]
    public void Local_server_and_base_path_are_respected()
    {
        const string server = "http://localhost:4567/nemo/";
        Assert.True(ExerciseLink.IsTrusted("http://localhost:4567/nemo/exercise/1c04d0aa3d584e94", server));
        Assert.False(ExerciseLink.IsTrusted("http://localhost:4567/exercise/1c04d0aa3d584e94", server));
        Assert.False(ExerciseLink.IsTrusted("http://localhost:4568/nemo/exercise/1c04d0aa3d584e94", server));
    }
}
