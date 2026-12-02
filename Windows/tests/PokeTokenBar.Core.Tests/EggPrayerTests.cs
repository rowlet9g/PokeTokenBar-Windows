using System.Text.Json;
using PokeTokenBar.Core;

namespace PokeTokenBar.Core.Tests;

public sealed class EggPrayerTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"PokePrayers-{Guid.NewGuid():N}");
    public EggPrayerTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);

    [Fact]
    public void Prayer_persists_without_touching_growth_rolls_wallet_or_guarantee()
    {
        var path = Path.Combine(_root, "state.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new CompanionState
        {
            UsedSinceInstall = 8_000_000_000, SpentTokens = 100_000_000,
            EggUsage = 1_234_567, PendingHatchId = 150, EggGuarantee = PokemonRarity.Rare,
            ClaimedTodayTokensByProvider = new() { ["codex"] = 5_000 },
            Inventory = new() { ["rareCandy"] = 7 },
        }));
        var store = new CompanionStore(path, randomSource: new NoRandom());
        var before = JsonSerializer.Serialize(store.ExportStateSnapshot());
        for (var i = 1; i <= 31; i++) Assert.Equal(i, store.Pray());
        Assert.Equal(31, new CompanionStore(path).EggPrayerCount);
        var after = store.ExportStateSnapshot();
        after.EggPrayerCount = 0;
        Assert.Equal(before, JsonSerializer.Serialize(after));
        var imported = SaveTransfer.Decode(SaveTransfer.Encode(store.ExportStateSnapshot(), "test", "test", DateTimeOffset.UtcNow));
        Assert.Equal(31, imported.State.EggPrayerCount);
    }

    [Fact]
    public async Task Hatching_clears_egg_count_and_a_new_egg_starts_fresh()
    {
        var path = Path.Combine(_root, "state.json");
        File.WriteAllText(path, JsonSerializer.Serialize(new CompanionState
        {
            UsedSinceInstall = 8_000_000_000, EggUsage = 5_000_000, PendingHatchId = 1, EggPrayerCount = 45,
        }));
        var store = new CompanionStore(path, BundledPokemonCatalog.Default);
        Assert.True(await store.EnsureHatchedAsync());
        Assert.Equal(0, store.EggPrayerCount);
        Assert.Null(store.Pray());
        Assert.True(store.BuyFreshEgg(FreshEggTier.Basic));
        Assert.Equal(1, store.Pray());
        Assert.Equal(0, store.EggUsage);
    }

    [Fact]
    public void Refresh_milestones_are_throttled_but_a_delayed_milestone_is_not_lost()
    {
        var gate = new EggPrayerRefreshGate();
        var now = DateTimeOffset.UtcNow;
        Assert.False(gate.TryRequestRefresh(29, now));
        Assert.True(gate.TryRequestRefresh(30, now));
        Assert.False(gate.TryRequestRefresh(31, now));
        Assert.False(gate.TryRequestRefresh(60, now.AddSeconds(1)));
        Assert.True(gate.TryRequestRefresh(61, now.AddSeconds(30)));
        Assert.False(gate.TryRequestRefresh(1, now.AddSeconds(31)));
        Assert.False(gate.TryRequestRefresh(30, now.AddSeconds(32)));
        Assert.True(gate.TryRequestRefresh(31, now.AddSeconds(60)));
        Assert.NotEqual(EggPrayerInteraction.HoverLine(29).Split('·')[1], EggPrayerInteraction.HoverLine(30).Split('·')[1]);
        Assert.Contains("기도", EggPrayerInteraction.HoverLine(long.MaxValue));
    }

    [Fact]
    public void Old_saves_default_to_zero_and_corrupt_counts_are_sanitized()
    {
        var path = Path.Combine(_root, "state.json");
        File.WriteAllText(path, "{}");
        Assert.Equal(0, new CompanionStore(path).EggPrayerCount);
        File.WriteAllText(path, "{\"eggPrayerCount\":-7}");
        Assert.Equal(1, new CompanionStore(path).Pray());
        File.WriteAllText(path, $"{{\"eggPrayerCount\":{long.MaxValue}}}");
        Assert.Equal(long.MaxValue, new CompanionStore(path).Pray());
    }

    private sealed class NoRandom : IRandomSource
    {
        public long NextInt64(long maxExclusive) => throw new InvalidOperationException("Prayer must not roll RNG.");
    }
}
