using System.Net;
using System.Security.Cryptography;
using PokeTokenBar.Core;
using PokeTokenBar.Platform.Windows;

namespace PokeTokenBar.Core.Tests;

public sealed class SpriteAnimationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), $"PokeAnimation-{Guid.NewGuid():N}");
    public SpriteAnimationTests() => Directory.CreateDirectory(_root);
    public void Dispose() => Directory.Delete(_root, recursive: true);
    private static byte[] Fixture(string name) => File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Fixtures", "Sprites", name));

    [Theory]
    [InlineData("pikachu.gif")]
    [InlineData("pikachu-back-shiny.gif")]
    public void Real_gifs_decode_to_distinct_transparent_frames_and_loop_at_original_speed(string name)
    {
        var sprite = DecodedPokemonSprite.Decode(Fixture(name));
        Assert.True(sprite.Frames.Count > 10);
        Assert.True(sprite.Frames.Select(frame => Convert.ToHexString(SHA256.HashData(frame.BgraPixels))).Distinct().Count() > 5);
        Assert.InRange(sprite.DurationMilliseconds, 500, 60_000);
        Assert.Equal(0, sprite.FrameAt(TimeSpan.Zero));
        Assert.Equal(1, sprite.FrameAt(TimeSpan.FromMilliseconds(sprite.Frames[0].DurationMilliseconds)));
        Assert.Equal(0, sprite.FrameAt(TimeSpan.FromMilliseconds(sprite.DurationMilliseconds)));
        Assert.True(sprite.VisibleBounds.Width <= sprite.Width && sprite.VisibleBounds.Height <= sprite.Height);
        Assert.Contains((byte)0, sprite.Frames[0].BgraPixels.Where((_, index) => index % 4 == 3));
        using var first = PokemonTrayIcon.Create(sprite, 0);
        using var next = PokemonTrayIcon.Create(sprite, 1);
        Assert.Equal(32, first.Width);
        Assert.Equal(first.Size, next.Size);
    }

    [Fact]
    public void Bundled_png_remains_a_valid_single_frame_fallback()
    {
        var sprite = DecodedPokemonSprite.Decode(BundledPokemonCatalog.Default.ReadSprite(1025, true)!);
        Assert.Single(sprite.Frames);
        Assert.Equal(0, sprite.FrameAt(TimeSpan.FromDays(2)));
        Assert.Throws<InvalidDataException>(() => DecodedPokemonSprite.Decode([1, 2, 3]));
    }

    [Fact]
    public async Task Shiny_back_animation_is_cached_and_known_missing_art_uses_bundled_png_without_a_request()
    {
        var gif = Fixture("pikachu-back-shiny.gif");
        var handler = new Handler(_ => new(HttpStatusCode.OK) { Content = new ByteArrayContent(gif) });
        using var http = new HttpClient(handler);
        var store = new PokemonSpriteStore(http, _root, BundledPokemonCatalog.Default);
        Assert.Equal(gif, await store.GetSpriteAsync(25, true, back: true, animated: true));
        Assert.Contains("animated/back/shiny/25.gif", handler.LastUri);
        Assert.Equal(gif, await new PokemonSpriteStore(http, _root, BundledPokemonCatalog.Default)
            .GetSpriteAsync(25, true, back: true, animated: true));
        Assert.True(PokemonSpriteStore.SupportsAnimation(651, false));
        Assert.False(PokemonSpriteStore.SupportsAnimation(1025, false));
        Assert.Equal(BundledPokemonCatalog.Default.ReadSprite(1025, false), await store.GetSpriteAsync(1025, false, animated: true));
        Assert.Equal(1, handler.Calls);
    }

    [Theory]
    [InlineData(HttpStatusCode.NotFound)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task Failed_animation_keeps_static_back_art_and_throttles_retries(HttpStatusCode status)
    {
        var png = BundledPokemonCatalog.Default.ReadSprite(25, false)!;
        var handler = new Handler(request => request.RequestUri!.AbsolutePath.EndsWith(".gif")
            ? new(status) : new(HttpStatusCode.OK) { Content = new ByteArrayContent(png) });
        using var http = new HttpClient(handler);
        var store = new PokemonSpriteStore(http, _root, BundledPokemonCatalog.Default);
        Assert.Equal(png, await store.GetSpriteAsync(25, false, back: true, animated: true));
        Assert.Equal(png, await store.GetSpriteAsync(25, false, back: true, animated: true));
        Assert.Equal(2, handler.Calls);
    }

    private sealed class Handler(Func<HttpRequestMessage, HttpResponseMessage> response) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        public string LastUri { get; private set; } = "";
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            LastUri = request.RequestUri!.AbsoluteUri;
            return Task.FromResult(response(request));
        }
    }
}
