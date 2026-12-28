using System.Text.Json;
using PokeTokenBar.Core;

namespace PokeTokenBar.Core.Tests;

public sealed class LegacyEggSaveTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("PokeLegacyEgg-").FullName;
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Legacy_egg_keeps_incubation_and_pending_hatch_across_save_and_transfer()
    {
        var path = Path.Combine(_root, "state.json");
        File.WriteAllText(path, """
            {"eggPrayerCount":31,"eggUsage":1234567,"pendingHatchId":150,"eggGuarantee":"rare"}
            """);
        var store = new CompanionStore(path);
        store.Persist();
        var saved = new CompanionStore(path).ExportStateSnapshot();
        var imported = SaveTransfer.Decode(SaveTransfer.Encode(saved, "test", "test", DateTimeOffset.UtcNow));
        Assert.Equal(31, imported.State.EggPrayerCount);
        Assert.Equal(1_234_567, imported.State.EggUsage);
        Assert.Equal(150, imported.State.PendingHatchId);
        Assert.Equal(PokemonRarity.Rare, imported.State.EggGuarantee);
    }

    [Fact]
    public async Task Hatching_a_legacy_egg_clears_its_count_for_the_next_egg()
    {
        var path = Path.Combine(_root, "state.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new CompanionState
        {
            UsedSinceInstall = 8_000_000_000, EggUsage = 5_000_000, PendingHatchId = 1, EggPrayerCount = 45,
        }));
        var store = new CompanionStore(path, BundledPokemonCatalog.Default);
        Assert.True(await store.EnsureHatchedAsync());
        Assert.Equal(1, store.CurrentSpeciesId);
        Assert.Equal(0, store.ExportStateSnapshot().EggPrayerCount);
        Assert.True(store.BuyFreshEgg(FreshEggTier.Basic));
        Assert.Equal(0, store.EggUsage);
        Assert.Equal(0, store.ExportStateSnapshot().EggPrayerCount);
    }
}
