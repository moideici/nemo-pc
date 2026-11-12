using NemoPc.Core.Startup;

namespace NemoPc.Tests;

public class SobreTests
{
    [Fact]
    public void Les_preferences_vides_et_enregistrees_restent_distinctes()
    {
        Assert.Equal("sobre", LocalPrefsData.Parse("{}").ThemeChoice);
        foreach (var choice in new[] { "auto", "", "neon", "sobre" })
        {
            var prefs = new LocalPrefsData { ThemeChoice = choice, FontFamily = "mono", AnimLevel = "marked" };
            var restored = LocalPrefsData.Parse(prefs.Serialize());
            Assert.Equal(choice, restored.ThemeChoice);
            Assert.Equal("mono", restored.FontFamily);
            Assert.Equal("marked", restored.AnimLevel);
        }
    }

    [Theory]
    [InlineData("MATHÉMATIQUES", "maths")]
    [InlineData("Français", "francais")]
    [InlineData("LECTURE", "francais")]
    [InlineData("Sciences physiques", "svt")]
    [InlineData("Biologie", "svt")]
    [InlineData("Histoire-Géographie", "histgeo")]
    [InlineData("Éducation civique", "histgeo")]
    [InlineData("ALLEMAND", "anglais")]
    [InlineData("Latin", "anglais")]
    [InlineData("EPS", "eps")]
    [InlineData("Éducation physique et sportive", "eps")]
    [InlineData("Physique-Chimie", "physique")]
    [InlineData("Technologie", "physique")]
    [InlineData("Arts plastiques", "arts")]
    [InlineData("THÉÂTRE", "arts")]
    [InlineData("Cine\u0301ma", "arts")]
    [InlineData("Martin", null)]
    [InlineData("départ", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void La_premiere_regle_du_site_gagne(string? subject, string? expected)
    {
        Assert.Equal(expected, SubjectTints.Classify(subject));
        if (expected is null) Assert.Null(SubjectTints.ForSubject(subject, false));
    }

    [Theory]
    [InlineData("maths", "#E3ECF4 #1F4E79 #2F6BA3", "#1B2B3A #A9CBEA #6FA8DC")]
    [InlineData("français", "#F1E6EE #7A2F5A #A8467F", "#33202D #E8B3D0 #CF7FAC")]
    [InlineData("svt", "#E1EFE7 #1F6B47 #2F8A5E", "#1B2F25 #9ED8B8 #5FB88A")]
    [InlineData("géographie", "#F2EBD9 #6B4E0F #A67D1E", "#332B17 #E6CC8A #C9A23F")]
    [InlineData("anglais", "#E8E6F4 #4A3F8F #6C5FBF", "#25213D #C3BCF0 #9488DC")]
    [InlineData("physique", "#DDEEF0 #19666F #2A8E9B", "#17303A #92D6DF #4FB5C3")]
    [InlineData("arts", "#F4E5DC #8A4520 #C2622D", "#38261C #F0BC9C #D98458")]
    [InlineData("eps", "#E9ECEF #3F4A55 #66727E", "#222A31 #BCC6CF #8A97A4")]
    public void Les_huit_teintes_exactes_sont_lisibles(string subject, string light, string dark)
    {
        foreach (var (isDark, expected) in new[] { (false, light), (true, dark) })
        {
            var tint = SubjectTints.ForSubject(subject, isDark)!;
            Assert.Equal(expected, $"{tint.Background.Hex} {tint.Ink.Hex} {tint.Dot.Hex}");
            var a = Luminance(tint.Background); var b = Luminance(tint.Ink);
            Assert.True((Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05) >= 4.5);
        }
    }

    private static double Luminance(Rgba c)
    {
        static double Linear(byte c) { var x = c / 255.0; return x <= 0.04045 ? x / 12.92 : Math.Pow((x + 0.055) / 1.055, 2.4); }
        return 0.2126 * Linear(c.R) + 0.7152 * Linear(c.G) + 0.0722 * Linear(c.B);
    }

    [Theory]
    [InlineData("sobre", 420, 45, 8, false)]
    [InlineData("marked", 672, 72, 16, true)]
    [InlineData("inconnu", 420, 45, 8, false)]
    public void Les_niveaux_respectent_les_durees_et_la_boucle(string level, int duration, int step, int distance, bool loop)
    {
        var plan = SobreAnimations.Plan(level);
        Assert.Equal(duration, plan.EntryMs); Assert.Equal(step, plan.StepMs); Assert.Equal(distance, plan.Distance);
        Assert.Equal(loop, plan.Loop);
        Assert.All(new[] { plan.EntryMs, plan.GrowMs, plan.CounterMs }, ms => Assert.InRange(ms, 120, 700));
        Assert.Equal(700, plan.CounterMs);
        Assert.Equal(new SobreAnimationPlan(0, 0, 0, 0, 0, false), SobreAnimations.Plan(level, reduced: true));
    }

    [Fact]
    public void None_coupe_tout() => Assert.Equal(new SobreAnimationPlan(0, 0, 0, 0, 0, false), SobreAnimations.Plan("none"));
}
