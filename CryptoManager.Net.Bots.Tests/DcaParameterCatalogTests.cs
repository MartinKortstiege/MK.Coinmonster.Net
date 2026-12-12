using System.Text.Json;
using CryptoManager.Net.Bots.Dca;
using CryptoManager.Net.Bots.Parameters;

namespace CryptoManager.Net.Bots.Tests;

public class DcaParameterCatalogTests
{
    /// <summary>Paths that are deliberately not parameters: identity strings and the stage-3 gate list.</summary>
    private static readonly string[] NonParameterPaths = ["schemaVersion", "exchange", "symbol", "entryGates"];

    [Test]
    public void Paths_AreUnique()
        => Assert.That(DcaParameterCatalog.All.Select(d => d.Path), Is.Unique);

    [Test]
    public void Defaults_MatchTheDefaultConfiguration()
    {
        var leaves = DcaConfigSchema.FlattenToLeaves(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));

        foreach (var descriptor in DcaParameterCatalog.All)
        {
            if (descriptor.IsOptional)
            {
                // Switched off by default: the leaf itself or its parent object is null.
                var nullLeaf = leaves.Where(l => descriptor.Path == l.Key || descriptor.Path.StartsWith(l.Key + ".", StringComparison.Ordinal));
                Assert.That(nullLeaf.Select(l => l.Value), Is.EqualTo(new[] { "null" }), descriptor.Path);
                continue;
            }

            Assert.That(leaves, Does.ContainKey(descriptor.Path), descriptor.Path);
            var expected = JsonSerializer.Serialize(descriptor.DefaultValue, descriptor.DefaultValue!.GetType(), DcaConfigSchema.SerializerOptions);
            Assert.That(leaves[descriptor.Path], Is.EqualTo(expected), descriptor.Path);
        }
    }

    [Test]
    public void EveryConfigLeaf_IsCoveredByADescriptor()
    {
        var leaves = DcaConfigSchema.FlattenToLeaves(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT")).Keys
            .Where(path => !NonParameterPaths.Contains(path));

        foreach (var leaf in leaves)
        {
            var covered = DcaParameterCatalog.All.Any(d => d.Path == leaf || d.Path.StartsWith(leaf + ".", StringComparison.Ordinal));
            Assert.That(covered, Is.True, $"No parameter descriptor for config field '{leaf}'");
        }
    }

    [Test]
    public void FieldClasses_MatchTheSchema()
    {
        foreach (var descriptor in DcaParameterCatalog.All)
        {
            Assert.That(descriptor.FieldClass, Is.EqualTo(DcaConfigSchema.GetFieldClass(descriptor.Path)), descriptor.Path);
        }
    }

    [Test]
    public void NumericDescriptors_HaveConsistentBoundsAndDefaults()
    {
        foreach (var descriptor in DcaParameterCatalog.All.Where(d => d.IsNumeric))
        {
            Assert.That(descriptor.Min, Is.Not.Null, descriptor.Path);
            Assert.That(descriptor.Max, Is.GreaterThan(descriptor.Min), descriptor.Path);
            if (descriptor.DefaultValue is decimal defaultValue)
            {
                Assert.That(defaultValue, Is.InRange(descriptor.Min!.Value, descriptor.Max!.Value), descriptor.Path);
            }
        }
    }

    [Test]
    public void EnumDescriptors_ExposeTheirValues_AndEveryDescriptorHasGermanTexts()
    {
        Assert.That(DcaParameterCatalog.Get("marginMode").EnumValues, Is.EqualTo(new[] { "Cross", "Isolated" }));

        foreach (var descriptor in DcaParameterCatalog.All)
        {
            Assert.That(descriptor.DisplayName, Is.Not.Empty, descriptor.Path);
            Assert.That(descriptor.InfoText, Is.Not.Empty, descriptor.Path);
            if (descriptor.Kind == ParameterKind.Enum)
            {
                Assert.That(descriptor.EnumValues, Is.Not.Empty, descriptor.Path);
            }
        }

        Assert.Throws<ArgumentException>(() => DcaParameterCatalog.Get("doesNotExist"));
    }
}
