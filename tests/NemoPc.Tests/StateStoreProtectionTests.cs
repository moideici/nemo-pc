using NemoPc.Core.Storage;
using Xunit;
using static NemoPc.Tests.TestData;

namespace NemoPc.Tests;

/// <summary>state.json chiffré (DPAPI dans l'app) : le modifier à la main ne fait plus sortir du verrou (critique sécurité tour 2).</summary>
public class StateStoreProtectionTests
{
    private sealed class XorProtector : ISecretProtector
    {
        public byte[] Protect(byte[] plain) => plain.Select(b => (byte)(b ^ 0x5A)).ToArray();
        public byte[] Unprotect(byte[] data) => data.Select(b => (byte)(b ^ 0x5A)).ToArray();
    }

    private static string TempPath() => Path.Combine(Path.GetTempPath(), "nemo-state-" + Guid.NewGuid().ToString("N"), "state.json");

    [Fact]
    public void Etat_chiffre_relu_et_illisible_en_clair()
    {
        var path = TempPath();
        var store = new StateStore(path, new XorProtector());
        store.MarkHandled("s1", Now);
        Assert.StartsWith(StateStore.ProtectedPrefix, File.ReadAllText(path));
        Assert.DoesNotContain("s1", File.ReadAllText(path));
        Assert.Contains("s1", new StateStore(path, new XorProtector()).Handled);
    }

    [Fact]
    public void Fichier_modifie_ou_reecrit_en_clair_l_etat_repart_de_zero_avec_les_verrous()
    {
        var path = TempPath();
        new StateStore(path, new XorProtector()).MarkHandled("s1", Now);
        File.WriteAllText(path, StateStore.ProtectedPrefix + "pas-du-base64!");
        Assert.Empty(new StateStore(path, new XorProtector()).Handled);
        File.WriteAllText(path, "{\"Handled\":{\"s2\":\"2026-09-28T15:25:00+00:00\"}}");
        Assert.Empty(new StateStore(path, new XorProtector()).Handled); // « session traitée » ajoutée à la main : ignorée
    }

    [Fact]
    public void Mise_a_jour_depuis_un_etat_en_clair_reprise_une_fois()
    {
        var path = TempPath();
        new StateStore(path).MarkHandled("s1", Now); // ancienne version : JSON en clair
        var upgraded = new StateStore(path, new XorProtector());
        Assert.Contains("s1", upgraded.Handled);
        upgraded.MarkWarned("s1", Now); // premier enregistrement chiffré
        Assert.StartsWith(StateStore.ProtectedPrefix, File.ReadAllText(path));
    }
}
