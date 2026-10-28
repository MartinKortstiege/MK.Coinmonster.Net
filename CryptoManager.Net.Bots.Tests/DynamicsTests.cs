using CryptoManager.Net.Bots.Backtesting;
using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>DCA-16 (Y1): the switchable "dynamics" block, config schema v2, what acts and what a run key sees.</summary>
public class DynamicsTests
{
    /// <summary>Hashes in config schema v2 - a config without dynamics must keep them (every later block is optional).</summary>
    public const string Tv1HashV2 = "a60d72337a42f804a710efd4cb16aadba8016704f206eda1f10bdc7947b3398a";

    public const string DefaultHashV2 = "ab0cf96f377b6860440b718c794bbd48b41883666072ee43851c60a56d7edc94";

    private static DcaBotConfig WithDynamics(bool enabled) => TestData.Tv1() with { Dynamics = new DynamicsSettings { Enabled = enabled } };

    [Test]
    public void AConfigWithoutDynamics_HasFixedV2Hashes()
    {
        Assert.That(DcaConfigSchema.CurrentVersion, Is.EqualTo(2));
        Assert.That(DcaConfigSchema.ComputeHash(TestData.Tv1()), Is.EqualTo(Tv1HashV2));
        Assert.That(DcaConfigSchema.ComputeHash(DcaBotConfig.CreateDefault("Bybit", "BTCUSDT")), Is.EqualTo(DefaultHashV2));
    }

    [Test]
    public void WithoutActiveBlocks_TheConfigActsAsTheStaticOne()
    {
        var plain = TestData.Tv1();

        Assert.That(DcaDynamics.Effective(plain), Is.SameAs(plain), "no dynamics: nothing to do");
        Assert.That(DcaDynamics.Effective(WithDynamics(false)), Is.EqualTo(plain), "main switch off");
        Assert.That(DcaDynamics.Effective(WithDynamics(true)), Is.EqualTo(plain), "switched on, but no block configured");
        Assert.That(DcaDynamics.IsDynamic(WithDynamics(true)), Is.False);
        Assert.That(DcaDynamics.ActiveBlocks(WithDynamics(true)), Is.Empty);
    }

    [Test]
    public void ToStatic_SwitchesOffAndKeepsTheSettings()
    {
        var statik = DcaDynamics.ToStatic(WithDynamics(true));

        Assert.That(statik.Dynamics, Is.EqualTo(new DynamicsSettings { Enabled = false }), "the blocks' settings stay");
        Assert.That(DcaDynamics.ToStatic(statik), Is.EqualTo(statik), "idempotent");
        Assert.That(DcaDynamics.ToStatic(TestData.Tv1()), Is.EqualTo(TestData.Tv1()));
        Assert.That(DcaDynamics.Effective(statik).Dynamics, Is.Null);
    }

    [Test]
    public void TheRunKey_SeesOnlyWhatActs_TheStoredConfigKeepsTheBlock()
    {
        var plain = TestData.Tv1();
        var staticHash = DcaConfigSchema.ComputeHash(plain);

        foreach (var config in new[] { WithDynamics(false), WithDynamics(true) })
        {
            Assert.That(DcaDynamics.RunHash(config), Is.EqualTo(staticHash), "same run as without dynamics - from the store");
            Assert.That(DcaConfigSchema.ComputeHash(config), Is.Not.EqualTo(staticHash), "the saved configuration keeps its block");
        }
    }

    [Test]
    public void TheDynamicsBlock_RoundTripsAndIsALadderField()
    {
        var json = DcaConfigSchema.ToCanonicalJson(WithDynamics(false));

        Assert.That(json, Does.EndWith("\"entryGates\":[],\"dynamics\":{\"enabled\":false}}"));
        Assert.That(DcaConfigSchema.ToCanonicalJson(DcaConfigSchema.Deserialize(json)), Is.EqualTo(json));
        Assert.That(DcaConfigSchema.GetFieldClass("dynamics.enabled"), Is.EqualTo(FieldClass.Ladder), "a running cycle keeps its behaviour");
    }

    [Test]
    public void EngineValidatorAndBacktest_RunTheEffectiveConfig()
    {
        var plain = TestData.Tv1();
        var switchedOff = WithDynamics(false);

        Assert.That(DcaBotState.Create("b", switchedOff, TestData.BtcRules()).Config, Is.EqualTo(plain));
        Assert.That(DcaConfigValidator.Evaluate(switchedOff, 80_000m, TestData.BtcRules()).Issues,
            Is.EqualTo(DcaConfigValidator.Evaluate(plain, 80_000m, TestData.BtcRules()).Issues));

        var settings = new BacktestSettings { FundingMode = FundingMode.Off };
        var candles = BacktestData.Synthetic(2);
        var a = BacktestRunner.Run(plain, candles, null, TestData.BtcRules(), settings);
        var b = BacktestRunner.Run(switchedOff, candles, null, TestData.BtcRules(), settings);
        Assert.That(BacktestResultSerializer.SerializeMetrics(b.Metrics), Is.EqualTo(BacktestResultSerializer.SerializeMetrics(a.Metrics)));
        Assert.That(b.Info.ConfigHash, Is.EqualTo(DcaConfigSchema.ComputeHash(switchedOff)), "the run names the configuration it was given");
    }
}
