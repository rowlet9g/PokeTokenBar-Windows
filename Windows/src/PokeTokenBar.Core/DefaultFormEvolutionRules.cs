using System.Text.Json;

namespace PokeTokenBar.Core;

/// <summary>Species ancestry can require a different variety than the bundled default sprite.</summary>
public static class DefaultFormEvolutionRules
{
    private static readonly Lazy<Dictionary<int, int>> RestrictedParents = new(() =>
    {
        using var stream = typeof(DefaultFormEvolutionRules).Assembly.GetManifestResourceStream("PokemonEvolutionRules.json")
            ?? throw new InvalidDataException("Bundled evolution form rules are missing.");
        var rules = JsonSerializer.Deserialize<Rules>(stream, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })
            ?? throw new InvalidDataException("Bundled evolution form rules are empty.");
        if (rules.SchemaVersion != 1 || rules.MaximumSpeciesId != PokemonAssets.MaximumSpeciesId
            || rules.ExcludedEdges.Any(edge => !PokemonAssets.HasSprite(edge.ParentSpeciesId)
                || !PokemonAssets.HasSprite(edge.ChildSpeciesId) || edge.ParentSpeciesId == edge.ChildSpeciesId))
            throw new InvalidDataException("Invalid bundled evolution form rules.");
        return rules.ExcludedEdges.ToDictionary(edge => edge.ChildSpeciesId, edge => edge.ParentSpeciesId);
    });

    public static bool IsRestricted(int parentSpeciesId, int childSpeciesId) =>
        RestrictedParents.Value.TryGetValue(childSpeciesId, out var parent) && parent == parentSpeciesId;

    public static bool ContainsRestrictedEvolution(IReadOnlyList<int> path) =>
        path.Zip(path.Skip(1), IsRestricted).Any(restricted => restricted);

    private sealed record Rules(int SchemaVersion, int MaximumSpeciesId, Edge[] ExcludedEdges);
    private sealed record Edge(int ParentSpeciesId, int ChildSpeciesId);
}
