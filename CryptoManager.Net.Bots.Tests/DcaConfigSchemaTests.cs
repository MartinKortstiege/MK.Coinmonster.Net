using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

public class DcaConfigSchemaTests
{
    private static DcaBotConfig FullyPopulated() => TestData.Tv1() with
    {
        TakeProfit = TestData.Tv1().TakeProfit with { Mode = TakeProfitMode.Trailing, TrailingActivationPct = 1.2m, TrailingDeviationPct = 0.3m },
        Risk = TestData.Tv1().Risk with
        {
            TotalProfitTarget = new ThresholdSetting { Value = 20m, Unit = ThresholdUnit.PercentOfMargin },
            MaxTotalLoss = new ThresholdSetting { Value = 50m, Unit = ThresholdUnit.Usdt },
            MaxPrice = 90000m,
            MinPrice = 60000m,
            ReinvestProfit = true
        },
        CycleCooldownSeconds = 30,
        Dynamics = new DynamicsSettings { Enabled = false }
    };

    [Test]
    public void SameConfig_GivesTheSameHash_AndAnyFieldChangeChangesIt()
    {
        var config = TestData.Tv1();
        var hash = DcaConfigSchema.ComputeHash(config);

        Assert.That(DcaConfigSchema.ComputeHash(TestData.Tv1()), Is.EqualTo(hash));
        Assert.That(hash, Has.Length.EqualTo(64).And.Matches("^[0-9a-f]+$"));
        Assert.That(DcaConfigSchema.ComputeHash(config with { Leverage = 11m }), Is.Not.EqualTo(hash));
        Assert.That(DcaConfigSchema.ComputeHash(config with { TakeProfit = config.TakeProfit with { Pct = 1.1m } }), Is.Not.EqualTo(hash));
        Assert.That(DcaConfigSchema.ComputeHash(config with { Risk = config.Risk with { MinPrice = 1m } }), Is.Not.EqualTo(hash));
    }

    [Test]
    public void DecimalScale_DoesNotChangeTheCanonicalJsonOrHash()
    {
        var plain = TestData.Tv1() with { Leverage = 10m, Risk = TestData.Tv1().Risk with { MaxPrice = 90000m } };
        var scaled = TestData.Tv1() with
        {
            Leverage = 10.00m,
            Averaging = TestData.Tv1().Averaging with { StepPct = 1.500m },
            Risk = TestData.Tv1().Risk with { MaxPrice = 90000.000m }
        };

        Assert.That(DcaConfigSchema.ToCanonicalJson(scaled), Is.EqualTo(DcaConfigSchema.ToCanonicalJson(plain)));
        Assert.That(DcaConfigSchema.ComputeHash(scaled), Is.EqualTo(DcaConfigSchema.ComputeHash(plain)));
        Assert.That(DcaConfigSchema.ToCanonicalJson(scaled), Does.Contain("\"maxPrice\":90000,"), "nullable decimals are normalized too");
    }

    [Test]
    public void CanonicalJson_HasTheDocumentedShape()
    {
        var json = DcaConfigSchema.ToCanonicalJson(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT"));

        Assert.That(json, Does.StartWith("{\"schemaVersion\":2,\"exchange\":\"Bybit\",\"symbol\":\"BTCUSDT\",\"direction\":\"Long\",\"leverage\":10,\"marginMode\":\"Cross\","));
        Assert.That(json, Does.Contain("\"averaging\":{\"margin\":75,\"count\":5,\"stepPct\":1.5,\"stepMultiplier\":1,\"amountMultiplier\":1,\"maxActive\":5}"));
        Assert.That(json, Does.Contain("\"totalProfitTarget\":null"), "nulls are written explicitly");
        Assert.That(json, Does.EndWith("\"cycleCooldownSeconds\":0,\"entryGates\":[]}"), "no dynamics block = static, not written");
        Assert.That(json, Does.Not.Contain("initialMargin"), "derived, never stored");
    }

    [Test]
    public void Version1_IsUpgradedToVersion2_AsTheStaticBot()
    {
        var v2 = DcaConfigSchema.ToCanonicalJson(TestData.Tv1());
        var v1 = v2.Replace("\"schemaVersion\":2", "\"schemaVersion\":1");

        var upgraded = DcaConfigSchema.Deserialize(v1);

        Assert.That(upgraded.SchemaVersion, Is.EqualTo(2));
        Assert.That(upgraded.Dynamics, Is.Null);
        Assert.That(DcaConfigSchema.ToCanonicalJson(upgraded), Is.EqualTo(v2));
    }

    [Test]
    public void Roundtrip_JsonToObjectToJson_IsIdentical()
    {
        var json = DcaConfigSchema.ToCanonicalJson(FullyPopulated());
        var parsed = DcaConfigSchema.Deserialize(json);

        Assert.That(DcaConfigSchema.ToCanonicalJson(parsed), Is.EqualTo(json));
        Assert.That(parsed.InitialMargin, Is.EqualTo(100m));
        Assert.That(parsed.Risk.MaxTotalLoss, Is.EqualTo(new ThresholdSetting { Value = 50m, Unit = ThresholdUnit.Usdt }));
    }

    [Test]
    public void EntryGateSettings_RoundtripUnchanged()
    {
        var json = DcaConfigSchema.ToCanonicalJson(TestData.Tv1()).Replace("\"entryGates\":[]", "\"entryGates\":[{\"kind\":\"MarketPhase\",\"allow\":[\"Range\"]}]");

        var parsed = DcaConfigSchema.Deserialize(json);

        Assert.That(parsed.EntryGates.Single().Kind, Is.EqualTo("MarketPhase"));
        Assert.That(DcaConfigSchema.ToCanonicalJson(parsed), Is.EqualTo(json));
    }

    [Test]
    public void Deserialize_RejectsNewerSchemaVersions()
    {
        var json = DcaConfigSchema.ToCanonicalJson(TestData.Tv1())
            .Replace($"\"schemaVersion\":{DcaConfigSchema.CurrentVersion}", $"\"schemaVersion\":{DcaConfigSchema.CurrentVersion + 1}");

        var ex = Assert.Throws<DcaConfigSchemaException>(() => DcaConfigSchema.Deserialize(json));
        Assert.That(ex!.Kind, Is.EqualTo(DcaConfigSchemaErrorKind.UnsupportedVersion));
    }

    [TestCase("not json")]
    [TestCase("[1,2]")]
    [TestCase("{\"exchange\":\"Bybit\"}")]
    [TestCase("{\"schemaVersion\":\"one\"}")]
    public void Deserialize_RejectsInvalidInput(string json)
    {
        var ex = Assert.Throws<DcaConfigSchemaException>(() => DcaConfigSchema.Deserialize(json));
        Assert.That(ex!.Kind, Is.EqualTo(DcaConfigSchemaErrorKind.InvalidJson));
    }

    [Test]
    public void Deserialize_RejectsUnknownAndMissingRequiredProperties()
    {
        var canonical = DcaConfigSchema.ToCanonicalJson(TestData.Tv1());

        var unknown = canonical.Replace("\"leverage\":10", "\"leverag\":10,\"leverage\":10");
        Assert.That(Assert.Throws<DcaConfigSchemaException>(() => DcaConfigSchema.Deserialize(unknown))!.Kind, Is.EqualTo(DcaConfigSchemaErrorKind.InvalidJson));

        var missing = canonical.Replace("\"symbol\":\"BTCUSDT\",", string.Empty);
        Assert.That(Assert.Throws<DcaConfigSchemaException>(() => DcaConfigSchema.Deserialize(missing))!.Kind, Is.EqualTo(DcaConfigSchemaErrorKind.InvalidJson));
    }

    [Test]
    public void ClassifyChanges_ReportsEachChangedLeafWithItsFieldClass()
    {
        var old = TestData.Tv1();
        var changed = old with
        {
            Leverage = 5m,
            Averaging = old.Averaging with { StepPct = 2m },
            TakeProfit = old.TakeProfit with { Pct = 1.5m }
        };

        var changes = DcaConfigSchema.ClassifyChanges(old, changed);

        Assert.That(changes, Is.EqualTo(new[]
        {
            new ConfigFieldChange("averaging.stepPct", FieldClass.Ladder),
            new ConfigFieldChange("leverage", FieldClass.Ladder),
            new ConfigFieldChange("takeProfit.pct", FieldClass.Risk)
        }));
    }

    [Test]
    public void ClassifyChanges_IdentityFieldsAndNullToObjectTransitions()
    {
        var old = TestData.Tv1();

        Assert.That(DcaConfigSchema.ClassifyChanges(old, old with { Symbol = "ETHUSDT" }),
            Is.EqualTo(new[] { new ConfigFieldChange("symbol", FieldClass.Identity) }));
        Assert.That(DcaConfigSchema.ClassifyChanges(old, old with { Direction = TradeDirection.Short }).Single().FieldClass,
            Is.EqualTo(FieldClass.Identity));

        var withTarget = old with { Risk = old.Risk with { TotalProfitTarget = new ThresholdSetting { Value = 20m } } };
        var changes = DcaConfigSchema.ClassifyChanges(old, withTarget);
        Assert.That(changes.Select(c => c.Path), Is.EqualTo(new[] { "risk.totalProfitTarget", "risk.totalProfitTarget.unit", "risk.totalProfitTarget.value" }));
        Assert.That(changes.Select(c => c.FieldClass), Is.All.EqualTo(FieldClass.Risk));

        Assert.That(DcaConfigSchema.ClassifyChanges(old, TestData.Tv1()), Is.Empty);
    }

    [Test]
    public void EveryLeafOfTheConfig_HasAFieldClass()
    {
        foreach (var path in DcaConfigSchema.FlattenToLeaves(FullyPopulated()).Keys.Where(p => p != "schemaVersion"))
        {
            Assert.DoesNotThrow(() => DcaConfigSchema.GetFieldClass(path), path);
        }

        Assert.Throws<ArgumentException>(() => DcaConfigSchema.GetFieldClass("somethingNew"));
        Assert.Throws<ArgumentException>(() => DcaConfigSchema.GetFieldClass("riskX"), "prefix match must respect segment boundaries");
    }
}
