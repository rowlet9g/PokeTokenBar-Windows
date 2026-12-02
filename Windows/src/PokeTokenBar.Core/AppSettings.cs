using System.Text.Json;
using System.Text.Json.Serialization;

namespace PokeTokenBar.Core;

public enum SpriteAnimationQuality { PowerSaver, Balanced, Smooth, Still }

public static class SpriteAnimationTiming
{
    public static TimeSpan FrameInterval(SpriteAnimationQuality quality) => quality switch
    {
        SpriteAnimationQuality.Smooth => TimeSpan.FromMilliseconds(100),
        SpriteAnimationQuality.Balanced => TimeSpan.FromMilliseconds(200),
        _ => TimeSpan.FromMilliseconds(400),
    };
}

public sealed record AppSettings
{
    public const int DefaultRefreshIntervalSeconds = 30;

    public int RefreshIntervalSeconds { get; init; } = DefaultRefreshIntervalSeconds;

    public string RemoteCodexSshHosts { get; init; } = string.Empty;

    public bool NotificationsEnabled { get; init; } = true;

    public bool AlwaysOnTop { get; init; } = true;

    public bool LaunchAtLogin { get; init; }

    public bool FloatingPetEnabled { get; init; }

    public bool AlwaysFacesBack { get; init; }

    public SpriteAnimationQuality AnimationQuality { get; init; } = SpriteAnimationQuality.PowerSaver;

    public int FloatingPetSize { get; init; } = 96;

    public double GrowthDifficulty { get; init; } = PokemonBalance.DefaultDifficulty;

    public double ShopDifficulty { get; init; } = PokemonBalance.DefaultDifficulty;

    public double? FloatingPetLeft { get; init; }

    public double? FloatingPetTop { get; init; }

    public AppSettings Normalize() => this with
    {
        RefreshIntervalSeconds = Math.Clamp(RefreshIntervalSeconds, 30, 60 * 60),
        RemoteCodexSshHosts = string.Join(", ", ParseRemoteCodexSshHosts(RemoteCodexSshHosts)),
        FloatingPetSize = Math.Clamp(FloatingPetSize, 64, 160),
        AnimationQuality = Enum.IsDefined(AnimationQuality) ? AnimationQuality : SpriteAnimationQuality.PowerSaver,
        GrowthDifficulty = PokemonBalance.ClampDifficulty(GrowthDifficulty),
        ShopDifficulty = PokemonBalance.ClampDifficulty(ShopDifficulty),
        FloatingPetLeft = NormalizeCoordinate(FloatingPetLeft),
        FloatingPetTop = NormalizeCoordinate(FloatingPetTop),
    };

    public static IReadOnlyList<string> ParseRemoteCodexSshHosts(string? value) =>
        (value ?? string.Empty)
            .Split([',', ';', '\r', '\n', '\t', ' '], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Where(IsSafeSshAlias)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();

    private static bool IsSafeSshAlias(string value) =>
        value.Length is > 0 and <= 128
        && char.IsLetterOrDigit(value[0])
        && value.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-');

    private static double? NormalizeCoordinate(double? value) =>
        value is { } number && double.IsFinite(number) ? number : null;
}

public sealed class AppSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _filePath;

    public AppSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        _filePath = Path.GetFullPath(filePath);
        Current = Load();
    }

    public AppSettings Current { get; private set; }

    public string? LastError { get; private set; }

    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var normalized = settings.Normalize();
        var directory = Path.GetDirectoryName(_filePath)
            ?? throw new InvalidOperationException("The settings path has no parent directory.");
        Directory.CreateDirectory(directory);
        var temporaryPath = $"{_filePath}.tmp-{Guid.NewGuid():N}";

        try
        {
            using (var stream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None))
            {
                JsonSerializer.Serialize(stream, normalized, JsonOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temporaryPath, _filePath, overwrite: true);
            Current = normalized;
            LastError = null;
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            LastError = error.Message;
            TryDelete(temporaryPath);
            throw;
        }
    }

    private AppSettings Load()
    {
        try
        {
            using var stream = new FileStream(
                _filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);
            return (JsonSerializer.Deserialize<AppSettings>(stream, JsonOptions) ?? new AppSettings())
                .Normalize();
        }
        catch (FileNotFoundException)
        {
            return new AppSettings();
        }
        catch (DirectoryNotFoundException)
        {
            return new AppSettings();
        }
        catch (Exception error) when (error is JsonException or IOException or UnauthorizedAccessException)
        {
            LastError = error.Message;
            return new AppSettings();
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            // The original settings file remains authoritative.
        }
    }
}
