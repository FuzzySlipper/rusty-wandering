using System.Text.Json;
using CraftSurvive.Game.Modules.People;

namespace CraftSurvive.Game.Tests;

/// <summary>Give the wardrobe contact sheet reproducible examples, independent of any one town's roster.</summary>
internal static class WardrobeSamples
{
    internal static void Write(PeopleCatalog people, string path)
    {
        const ulong SamplesPerOutfit = 256;
        using var file = File.Create(path);
        using var writer = new Utf8JsonWriter(file);
        writer.WriteStartArray();
        foreach (var archetype in people.Archetypes!.All.Values.OrderBy(a => a.Id, StringComparer.Ordinal))
        foreach (var outfit in archetype.EnsembleList)
        {
            // Hold build and complexion steady across outfits so differences in cut remain legible.
            var look = new PersonLookSpec(
                ProfileId: "wardrobe", ArchetypeId: archetype.Id, SkinMode: people.Looks.SkinMode,
                IrisPx: people.Looks.IrisPx, HeightMetres: archetype.Gender == PersonGender.Male ? 1.78 : 1.64,
                AgeParam: 0.42, MuscleParam: 0.45, FatParam: 0.25,
                SkinTone: "#d2a283", HairColour: "#3b2a1e", EyeColour: "#554434",
                PaletteId: "slate-blue", AccentColour: "#4c6278",
                GarmentSlots: new Dictionary<string, string>(), WardrobeTags: [], EnsembleId: outfit.Id);
            writer.WriteStartObject();
            writer.WriteString("archetype", archetype.Id);
            writer.WriteString("ensemble", outfit.Id);
            writer.WriteStartArray("recipes");
            for (ulong seed = 1; seed <= SamplesPerOutfit; seed++)
                writer.WriteRawValue(PersonRecipeBuilder.BuildUtf8(look, archetype.Gender, seed, people.Archetypes));
            writer.WriteEndArray();
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }
}
