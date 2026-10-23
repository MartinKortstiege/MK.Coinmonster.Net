using CryptoManager.Net.Bots.Core;

namespace CryptoManager.Net.Bots.Tests;

public class DecimalRoundingTests
{
    [TestCase(0.003125, 0.001, 0.003)]
    [TestCase(0.004697, 0.001, 0.004)]
    [TestCase(0.003, 0.001, 0.003)]
    [TestCase(78800.04, 0.1, 78800.0)]
    public void FloorToStep_RoundsDownToTheGrid(decimal value, decimal step, decimal expected)
        => Assert.That(DecimalRounding.FloorToStep(value, step), Is.EqualTo(expected));

    [TestCase(78460.84, 0.1, 78460.9)]
    [TestCase(78460.9, 0.1, 78460.9)]
    [TestCase(0.0000625, 0.001, 0.001)]
    public void CeilToStep_RoundsUpToTheGrid(decimal value, decimal step, decimal expected)
        => Assert.That(DecimalRounding.CeilToStep(value, step), Is.EqualTo(expected));

    [TestCase(0)]
    [TestCase(-1)]
    public void UnknownStep_LeavesTheValueUnchanged(decimal step)
    {
        Assert.That(DecimalRounding.FloorToStep(1.23456m, step), Is.EqualTo(1.23456m));
        Assert.That(DecimalRounding.CeilToStep(1.23456m, step), Is.EqualTo(1.23456m));
    }

    [Test]
    public void RoundPrice_FollowsTheRequestedDirection()
    {
        Assert.That(DecimalRounding.RoundPrice(73799.83m, 0.1m, PriceRounding.Down), Is.EqualTo(73799.8m));
        Assert.That(DecimalRounding.RoundPrice(73799.83m, 0.1m, PriceRounding.Up), Is.EqualTo(73799.9m));
    }
}
