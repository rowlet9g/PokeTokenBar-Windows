using System.Collections.Concurrent;
using System.Net;
using System.Text.Json;

namespace PokeTokenBar.Core;

public sealed class PokemonSpriteStore
{
    private static readonly byte[] PngSignature = [137, 80, 78, 71, 13, 10, 26, 10];
    private readonly HttpClient _httpClient;
    private readonly string _cacheDirectory;
    private readonly BundledPokemonCatalog? _catalog;
    public const string SourceRevision = "8491ffde1b247e4de574d4bb8e24b7bd9fa876fa";
    private readonly ConcurrentDictionary<string, DateTimeOffset> _retryAfter = new();
    private readonly SemaphoreSlim _downloadGate = new(1, 1);
    private static readonly Lazy<Dictionary<string, HashSet<int>>> AnimatedAssets = new(() =>
    {
        using var stream = typeof(PokemonSpriteStore).Assembly.GetManifestResourceStream("PokemonAnimatedSprites.json")!;
        using var json = JsonDocument.Parse(stream);
        if (json.RootElement.GetProperty("revision").GetString() != SourceRevision)
            throw new InvalidDataException("Sprite index revision does not match the asset source.");
        return new[] { "front", "shiny", "back", "backShiny" }.ToDictionary(key => key,
            key => json.RootElement.GetProperty(key).EnumerateArray().Select(id => id.GetInt32()).ToHashSet());
    });

    public static bool SupportsAnimation(int speciesId, bool shiny, bool back = false) =>
        AnimatedAssets.Value[back ? shiny ? "backShiny" : "back" : shiny ? "shiny" : "front"].Contains(speciesId);

    public PokemonSpriteStore(HttpClient httpClient, string cacheDirectory, BundledPokemonCatalog? catalog = null)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _cacheDirectory = Path.GetFullPath(cacheDirectory);
        _catalog = catalog;
        Directory.CreateDirectory(_cacheDirectory);
    }

    public async Task<byte[]?> GetSpriteAsync(
        int speciesId,
        bool shiny,
        CancellationToken cancellationToken = default,
        bool back = false,
        bool animated = false)
    {
        if (!PokemonAssets.HasSprite(speciesId))
        {
            return null;
        }

        if (animated && SupportsAnimation(speciesId, shiny, back))
        {
            var facing = back ? "back/" : "";
            var color = shiny ? "shiny/" : "";
            var file = $"{SourceRevision}-{(back ? "back-" : "")}{(shiny ? "shiny-" : "")}{speciesId}.gif";
            var animation = await ReadOptionalSpriteAsync(file,
                $"versions/generation-v/black-white/animated/{facing}{color}{speciesId}.gif", cancellationToken, gif: true)
                .ConfigureAwait(false);
            if (animation is not null) return animation;
        }

        if (back)
        {
            var backVariant = shiny ? "shiny/" : string.Empty;
            var file = $"{SourceRevision}-back-{(shiny ? "shiny-" : "")}{speciesId}.png";
            var remote = await ReadOptionalSpriteAsync(file, $"back/{backVariant}{speciesId}.png", cancellationToken)
                .ConfigureAwait(false);
            if (remote is not null) return remote;
            // Some species have no back art. Keep the real front sprite visible,
            // including when offline; never replace a missing back with a mirror.
            return await GetSpriteAsync(speciesId, shiny, cancellationToken, animated: animated).ConfigureAwait(false);
        }

        // Release-pinned assets take precedence over legacy caches and need no network.
        if (_catalog is not null) return _catalog.ReadSprite(speciesId, shiny);

        var fileName = shiny ? $"shiny-{speciesId}.png" : $"{speciesId}.png";
        var path = Path.Combine(_cacheDirectory, fileName);
        var cached = await ReadValidPngAsync(path, cancellationToken).ConfigureAwait(false);
        if (cached is not null)
        {
            return cached;
        }

        var variant = shiny ? "shiny/" : string.Empty;
        var uri = new Uri(
            $"https://raw.githubusercontent.com/PokeAPI/sprites/master/sprites/pokemon/{variant}{speciesId}.png");
        using var response = await _httpClient.GetAsync(
            uri,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength is > 1_048_576)
        {
            throw new InvalidDataException("Pokémon sprite exceeded the 1 MiB safety limit.");
        }

        var bytes = await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false);
        if (!HasPngSignature(bytes))
        {
            throw new InvalidDataException("Pokémon sprite response was not a PNG image.");
        }

        var temporaryPath = $"{path}.tmp-{Guid.NewGuid():N}";
        try
        {
            await File.WriteAllBytesAsync(temporaryPath, bytes, cancellationToken).ConfigureAwait(false);
            File.Move(temporaryPath, path, overwrite: true);
        }
        finally
        {
            try
            {
                File.Delete(temporaryPath);
            }
            catch (IOException)
            {
                // A stale temporary cache is harmless.
            }
            catch (UnauthorizedAccessException)
            {
                // A stale temporary cache is harmless.
            }
        }

        return bytes;
    }

    private async Task<byte[]?> ReadOptionalSpriteAsync(string fileName, string assetPath,
        CancellationToken cancellationToken, bool gif = false)
    {
        await _downloadGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var path = Path.Combine(_cacheDirectory, fileName);
            var cached = await ReadValidPngAsync(path, cancellationToken, gif).ConfigureAwait(false);
            if (cached is not null) return cached;
            if (_retryAfter.TryGetValue(fileName, out var retry) && retry > DateTimeOffset.UtcNow) return null;
            try
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                using var response = await _httpClient.GetAsync(
                    $"https://raw.githubusercontent.com/PokeAPI/sprites/{SourceRevision}/sprites/pokemon/{assetPath}",
                    HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    _retryAfter[fileName] = DateTimeOffset.MaxValue;
                    return null;
                }
                response.EnsureSuccessStatusCode();
                const int limit = 4_194_304;
                if (response.Content.Headers.ContentLength is > limit) throw new InvalidDataException("Sprite is too large.");
                await using var stream = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
                using var buffer = new MemoryStream();
                var chunk = new byte[8192];
                int read;
                while ((read = await stream.ReadAsync(chunk, timeout.Token).ConfigureAwait(false)) > 0)
                {
                    if (buffer.Length + read > limit) throw new InvalidDataException("Sprite is too large.");
                    buffer.Write(chunk, 0, read);
                }
                var bytes = buffer.ToArray();
                if (!(gif ? HasGifSignature(bytes) : HasPngSignature(bytes))) throw new InvalidDataException("Invalid sprite image.");
                var temporary = $"{path}.tmp-{Guid.NewGuid():N}";
                try
                {
                    await File.WriteAllBytesAsync(temporary, bytes, cancellationToken).ConfigureAwait(false);
                    File.Move(temporary, path, overwrite: true);
                }
                finally
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
                return bytes;
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { }
            catch (Exception error) when (error is HttpRequestException or IOException or UnauthorizedAccessException) { }
            _retryAfter[fileName] = DateTimeOffset.UtcNow.AddMinutes(5);
            return null;
        }
        finally { _downloadGate.Release(); }
    }

    private static async Task<byte[]?> ReadValidPngAsync(
        string path,
        CancellationToken cancellationToken, bool gif = false)
    {
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            if (new FileInfo(path).Length > 4_194_304) return null;
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return (gif ? HasGifSignature(bytes) : HasPngSignature(bytes)) ? bytes : null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static bool HasPngSignature(ReadOnlySpan<byte> bytes) =>
        bytes.Length >= PngSignature.Length
        && bytes[..PngSignature.Length].SequenceEqual(PngSignature);

    private static bool HasGifSignature(ReadOnlySpan<byte> bytes) => bytes.Length >= 13
        && (bytes[..6].SequenceEqual("GIF89a"u8) || bytes[..6].SequenceEqual("GIF87a"u8));
}
