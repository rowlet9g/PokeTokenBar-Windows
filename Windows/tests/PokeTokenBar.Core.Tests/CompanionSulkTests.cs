using System.Net;
using PokeTokenBar.Core;

namespace PokeTokenBar.Core.Tests;

public sealed class CompanionSulkTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Three_hours_without_usage_sulks_and_new_usage_faces_forward()
    {
        Assert.False(Sulk(Now.AddHours(-3).AddSeconds(1)));
        Assert.True(Sulk(Now.AddHours(-3)));
        Assert.False(Sulk(Now));
        Assert.Contains("3시간째", LimitInteraction.Mood(true, true, 100, 0, [], Now, Now.AddHours(-3)));
        Assert.Contains("3일째", LimitInteraction.Mood(true, true, 0, 0, [], Now, Now.AddDays(-3)));
    }

    [Fact]
    public void Unknown_history_eggs_future_clocks_and_fresh_limits_do_not_sulk()
    {
        Assert.False(Sulk(null));
        Assert.False(Sulk(Now.AddHours(1)));
        Assert.False(LimitInteraction.IsSulking(false, true, Now.AddDays(-1), [], Now));
        Assert.False(LimitInteraction.IsSulking(true, false, Now.AddDays(-1), [], Now));
        ProviderRateLimitSnapshot[] limits = [new("codex", "Codex", null,
            [new("primary", "5시간", 95, Now.AddHours(1), 300)], Now)];
        Assert.False(LimitInteraction.IsSulking(true, true, Now.AddDays(-1), limits, Now));
        Assert.True(LimitInteraction.IsSulking(true, true, Now.AddDays(-1), limits, Now.AddMinutes(3)));
        Assert.False(LimitInteraction.FacesBack(false, true, true));
        Assert.True(LimitInteraction.FacesBack(true, true, false));
        Assert.True(LimitInteraction.FacesBack(true, false, true));
        Assert.False(LimitInteraction.FacesBack(true, false, false));
    }

    [Fact]
    public void Activity_uses_token_timestamp_not_refresh_time_or_midnight()
    {
        var last = Now.AddHours(-4);
        UsageEntry Entry(DateTimeOffset at, long tokens) => new(at.ToString("O"), at,
            DateOnly.FromDateTime(at.LocalDateTime), "test", tokens, 0, 0, 0);
        UsageEntry[] entries = [Entry(last, 20), Entry(Now, 0), Entry(Now.AddHours(1), 100)];
        var snapshot = CodexUsageProvider.BuildSnapshot("codex", "Codex", entries, Now)!;
        Assert.Equal(last, snapshot.LastUsageAt);
        Assert.Equal(Now, snapshot.FetchedAt);
        Assert.True(Sulk(snapshot.LastUsageAt));
        Assert.Null(UsageAggregation.LastUsage([], Now));
        var midnight = new DateTimeOffset(2026, 12, 3, 0, 0, 0, TimeSpan.Zero);
        Assert.False(LimitInteraction.IsSulking(true, true, midnight.AddMinutes(-1), [], midnight));
        Assert.True(LimitInteraction.IsSulking(true, true, midnight.AddHours(-4), [], midnight));
    }

    [Fact]
    public async Task Back_art_uses_pinned_source_and_survives_offline_cache_reads()
    {
        using var temporary = TemporaryDirectory.Create();
        var art = BundledPokemonCatalog.Default.ReadSprite(25, true)!;
        var handler = new SpriteHandler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(art) });
        using var http = new HttpClient(handler);
        var store = new PokemonSpriteStore(http, temporary.Path, BundledPokemonCatalog.Default);
        Assert.Equal(art, await store.GetSpriteAsync(25, true, back: true));
        Assert.Contains($"/{PokemonSpriteStore.SourceRevision}/sprites/pokemon/back/shiny/25.png", handler.LastUri);
        handler.Response = _ => throw new HttpRequestException("offline");
        var reopened = new PokemonSpriteStore(http, temporary.Path, BundledPokemonCatalog.Default);
        Assert.Equal(art, await reopened.GetSpriteAsync(25, true, back: true));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Missing_or_unavailable_back_falls_back_and_does_not_hammer_server(HttpStatusCode status)
    {
        using var temporary = TemporaryDirectory.Create();
        var handler = new SpriteHandler(_ => new(status));
        using var http = new HttpClient(handler);
        var store = new PokemonSpriteStore(http, temporary.Path, BundledPokemonCatalog.Default);
        var front = BundledPokemonCatalog.Default.ReadSprite(1025, false);
        Assert.Equal(front, await store.GetSpriteAsync(1025, false, back: true));
        Assert.Equal(front, await store.GetSpriteAsync(1025, false, back: true));
        Assert.Equal(1, handler.Calls);
    }

    private static bool Sulk(DateTimeOffset? last) => LimitInteraction.IsSulking(true, true, last, [], Now);
    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"PokeSulk-{Guid.NewGuid():N}");
        public static TemporaryDirectory Create()
        {
            var directory = new TemporaryDirectory();
            Directory.CreateDirectory(directory.Path);
            return directory;
        }
        public void Dispose() => Directory.Delete(Path, recursive: true);
    }

    private sealed class SpriteHandler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string LastUri { get; private set; } = "";
        public Func<HttpRequestMessage, HttpResponseMessage> Response { get; set; } = response;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            LastUri = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(Response(request));
        }
    }
}
