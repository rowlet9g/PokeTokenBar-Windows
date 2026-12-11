using System.Text.Json;
using System.Text.Json.Serialization;

namespace PokeTokenBar.Core.Tests;

public sealed class RegionalEvolutionTests
{
    private static readonly DateOnly Today = new(2026, 12, 11);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    [Theory]
    [InlineData(263, 862)] [InlineData(52, 863)] [InlineData(222, 864)]
    [InlineData(83, 865)] [InlineData(439, 866)] [InlineData(562, 867)]
    [InlineData(550, 902)] [InlineData(215, 903)] [InlineData(211, 904)] [InlineData(194, 980)]
    public async Task Default_varieties_do_not_evolve_into_alternate_parent_exclusives(int root, int excluded)
    {
        var catalog = BundledPokemonCatalog.Default;
        var normal = await catalog.GetEvolutionLineAsync(root);
        Assert.DoesNotContain(excluded, normal.Tree.SpeciesIds());
        // Keep every supported species obtainable without inventing a regional sprite.
        Assert.NotNull(await catalog.GetBaseSpeciesAsync(excluded));
        var standalone = await catalog.GetEvolutionLineAsync(excluded);
        Assert.Equal(new[] { excluded }, standalone.Tree.SpeciesIds());
    }

    [Theory]
    [InlineData(123, 900)] [InlineData(624, 983)] [InlineData(56, 979)]
    [InlineData(234, 899)] [InlineData(216, 901)] [InlineData(664, 666)]
    public async Task Valid_default_variety_evolutions_survive_region_and_cosmetic_form_conditions(int root, int final)
    {
        var line = await BundledPokemonCatalog.Default.GetEvolutionLineAsync(root);
        Assert.Contains(final, line.Tree.SpeciesIds());
    }

    [Theory]
    [InlineData(0, 8_743_361L)]
    [InlineData(1, 100_000_000L)]
    public async Task Repair_keeps_reached_form_earned_growth_wallet_and_dex_then_graduates_as_linoone(int stage, long used)
    {
        using var f = new Fixture(Zigzagoon(stage, used));
        var store = f.Load();
        var before = store.ExportStateSnapshot();
        Assert.True(await store.EnsureHatchedAsync());
        var after = store.ExportStateSnapshot();
        var active = after.ActivePokemon!;
        Assert.Equal(new[] { 263, 264 }, active.PlannedPathIds);
        Assert.Equal(before.ActivePokemon!.PathIds, active.PathIds);
        Assert.Equal(used, active.UsedAtStage);
        Assert.Equal(2, active.TotalForms);
        Assert.Equal(3, active.GrowthScheduleForms);
        Assert.True(active.IsShiny);
        Assert.Equal(PokemonNature.Impish, active.Nature);
        Assert.True(File.Exists(f.BackupPath));
        var backup = File.ReadAllBytes(f.BackupPath);
        Assert.Equal(new[] { 263, 264, 862 }, JsonSerializer.Deserialize<CompanionState>(backup, Json)!.ActivePokemon!.PlannedPathIds);
        // Only the active route and its cost schedule may change.
        after.ActivePokemon = before.ActivePokemon;
        Assert.Equal(JsonSerializer.Serialize(before, Json), JsonSerializer.Serialize(after, Json));

        var transfer = SaveTransfer.Decode(SaveTransfer.Encode(store.ExportStateSnapshot(), "test", "test", DateTimeOffset.UtcNow));
        Assert.Equal(3, transfer.State.ActivePokemon!.GrowthScheduleForms);
        var restarted = f.Load();
        Assert.False(await restarted.EnsureHatchedAsync());
        Assert.Equal(used, restarted.ActiveUsedAtStage);
        Assert.Equal(backup, File.ReadAllBytes(f.BackupPath));
        long newUsage = 0;
        if (stage == 0)
        {
            Assert.Equal(125_000_000 - used, restarted.TokensToNextStage);
            newUsage += restarted.TokensToNextStage;
            restarted.Update(new Dictionary<string, long> { ["codex"] = newUsage }, Today, true);
            Assert.Equal(264, restarted.CurrentSpeciesId);
        }
        Assert.Equal(625_000_000 - (stage == 1 ? used : 0), restarted.TokensToNextStage);
        newUsage += restarted.TokensToNextStage;
        restarted.Update(new Dictionary<string, long> { ["codex"] = newUsage }, Today, true);
        var finished = restarted.ExportStateSnapshot();
        Assert.Null(finished.ActivePokemon);
        Assert.Equal(264, finished.Dex.Last().FinalId);
        Assert.Equal(new[] { 263, 264 }, finished.Dex.Last().ChainOrder);
        Assert.Equal(750_000_000, newUsage + used + (stage == 1 ? 125_000_000 : 0));
    }

    [Fact]
    public async Task Fresh_zigzagoon_uses_the_normal_two_stage_costs()
    {
        var state = Zigzagoon(0, 0);
        state.ActivePokemon = null;
        state.EggUsage = PokemonBalance.EggHatchThreshold;
        state.PendingHatchId = 263;
        using var f = new Fixture(state);
        var store = f.Load();
        Assert.True(await store.EnsureHatchedAsync());
        Assert.Equal(new[] { 263, 264 }, store.ExportStateSnapshot().ActivePokemon!.PlannedPathIds);
        Assert.Equal(0, store.ExportStateSnapshot().ActivePokemon!.GrowthScheduleForms);
        Assert.Equal(250_000_000, store.TokensToNextStage);
        Assert.False(File.Exists(f.BackupPath));
    }

    [Fact]
    public async Task Already_reached_obstagoon_is_not_rolled_back_or_frozen()
    {
        using var f = new Fixture(Zigzagoon(2, 100_000_000));
        var store = f.Load();
        Assert.False(await store.EnsureHatchedAsync());
        Assert.Equal(862, store.CurrentSpeciesId);
        Assert.Equal(275_000_000, store.TokensToNextStage);
        store.Update(new Dictionary<string, long> { ["codex"] = 275_000_000 }, Today, true);
        Assert.False(store.HasActivePokemon);
        Assert.Equal(862, store.ExportStateSnapshot().Dex.Last().FinalId);
        Assert.Equal(new[] { 263, 264, 862 }, store.ExportStateSnapshot().Dex.Last().ChainOrder);
        var unreached = BundledPokemonCatalog.Default.GetTreePreservingReachedForms(263, [263, 264])!;
        Assert.DoesNotContain(862, unreached.SpeciesIds());
    }

    [Fact]
    public async Task Invalid_future_branch_is_replaced_with_a_valid_default_evolution()
    {
        var state = Zigzagoon(0, 23_456_789);
        state.ActivePokemon!.BaseId = 52;
        state.ActivePokemon.PathIds = [52];
        state.ActivePokemon.PlannedPathIds = [52, 863];
        state.ActivePokemon.TotalForms = 2;
        using var f = new Fixture(state);
        var store = f.Load();
        Assert.True(await store.EnsureHatchedAsync());
        Assert.Equal(new[] { 52, 53 }, store.ExportStateSnapshot().ActivePokemon!.PlannedPathIds);
        Assert.Equal(23_456_789, store.ActiveUsedAtStage);
        Assert.Equal(250_000_000 - 23_456_789, store.TokensToNextStage);
    }

    [Theory]
    [InlineData(false, 0.1)] [InlineData(false, 0.75)] [InlineData(false, 2)]
    [InlineData(true, 0.1)] [InlineData(true, 0.75)] [InlineData(true, 1)]
    public async Task Merged_final_phase_preserves_difficulty_and_repeat_growth_bonus(bool boosted, double difficulty)
    {
        var state = Zigzagoon(1, 1_234_567);
        state.ActivePokemon!.HasGrowthBoost = boosted;
        state.GrowthDifficultyBasis = difficulty;
        using var f = new Fixture(state);
        var store = f.Load(new AppSettings { GrowthDifficulty = difficulty });
        Assert.True(await store.EnsureHatchedAsync());
        Assert.Equal(1_234_567, store.ActiveUsedAtStage);
        var expected = PokemonBalance.Scaled(boosted ? 312_500_000 : 625_000_000, difficulty);
        Assert.Equal(expected - 1_234_567, store.TokensToNextStage);
        var settingsStore = new AppSettingsStore(Path.Combine(f.Root, "settings.json"));
        store.SaveSettings(settingsStore, new AppSettings { GrowthDifficulty = 1 });
        var saved = store.ActiveUsedAtStage;
        var reloaded = f.Load();
        await reloaded.EnsureHatchedAsync();
        Assert.Equal(saved, reloaded.ActiveUsedAtStage);
        Assert.Equal((boosted ? 312_500_000 : 625_000_000) - saved, reloaded.TokensToNextStage);
    }

    [Fact]
    public async Task Failed_recovery_backup_does_not_partially_change_the_live_route()
    {
        using var f = new Fixture(Zigzagoon(0, 8_743_361));
        Directory.CreateDirectory(f.BackupPath);
        var store = f.Load();
        var before = JsonSerializer.Serialize(store.ExportStateSnapshot(), Json);
        var error = await Record.ExceptionAsync(() => store.EnsureHatchedAsync());
        Assert.True(error is IOException or UnauthorizedAccessException, error?.ToString());
        Assert.Equal(before, JsonSerializer.Serialize(store.ExportStateSnapshot(), Json));
    }

    private static CompanionState Zigzagoon(int stage, long used) => new()
    {
        InstallBaselineSet = true, LastDate = "2026-12-11",
        ClaimedTodayTokensByProvider = new() { ["codex"] = 0 },
        UsedSinceInstall = 4_000_000_000, SpentTokens = 1_000_000_000,
        Inventory = new() { ["rareCandy"] = 7 },
        Dex = [new PokemonDexEntry { Id = "existing", BaseId = 1, FinalId = 3, ChainOrder = [1, 2, 3] }],
        ActivePokemon = new PokemonMonState
        {
            BaseId = 263, PathIds = new[] { 263, 264, 862 }.Take(stage + 1).ToList(),
            PlannedPathIds = [263, 264, 862], StageIndex = stage, TotalForms = 3, UsedAtStage = used,
            EvolutionCatalogMaximumSpeciesId = 1025, Rarity = PokemonRarity.Common,
            IsShiny = true, Nature = PokemonNature.Impish,
            Names = new() { [263] = "지그제구리", [264] = "직구리", [862] = "가로막구리" },
        },
    };

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "PTB-Regional-" + Guid.NewGuid().ToString("N"));
        private string StatePath => Path.Combine(Root, "state.json");
        public string BackupPath => Path.ChangeExtension(StatePath, ".before-form-evolution-fix.json");
        public Fixture(CompanionState state)
        {
            Directory.CreateDirectory(Root);
            File.WriteAllText(StatePath, JsonSerializer.Serialize(state, Json));
        }
        public CompanionStore Load(AppSettings? settings = null) =>
            new(StatePath, BundledPokemonCatalog.Default, new FirstRandom(), settings: settings);
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class FirstRandom : IRandomSource { public long NextInt64(long maximum) => 0; }
}
