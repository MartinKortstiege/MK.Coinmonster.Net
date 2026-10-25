using CryptoManager.Net.Bots.Dca;

namespace CryptoManager.Net.Bots.Tests;

/// <summary>Export/import of a configuration file (story DCA-7 AK 5) - the import can't be driven in the app (native file
/// dialog), so it is covered here.</summary>
public class DcaConfigExportTests
{
    private static readonly DateTime ExportedAt = new(2026, 10, 25, 12, 0, 0, DateTimeKind.Utc);

    [Test]
    public void WriteThenRead_GivesTheSameConfigNameAndNote()
    {
        var config = TestData.Tv1();
        var json = DcaConfigExport.Write("BTC lang", config, "Notiz", ExportedAt);

        var file = DcaConfigExport.Read(json);

        Assert.That(file.Name, Is.EqualTo("BTC lang"));
        Assert.That(file.Note, Is.EqualTo("Notiz"));
        Assert.That(DcaConfigSchema.ComputeHash(file.Config), Is.EqualTo(DcaConfigSchema.ComputeHash(config)));
        Assert.That(json, Does.Contain("\"format\": \"coinmonster.dca-config\"").And.Contain("\"exportedAt\": \"2026-10-25T12:00:00.0000000Z\""));
    }

    [Test]
    public void MissingName_FallsBackToTheSymbol()
    {
        var json = DcaConfigExport.Write("x", TestData.Tv1(), null, ExportedAt).Replace("\"name\": \"x\"", "\"name\": null");

        Assert.That(DcaConfigExport.Read(json).Name, Is.EqualTo($"{TestData.Tv1().Symbol} Import"));
    }

    [TestCase("kein json")]
    [TestCase("[1, 2]")]
    [TestCase("{\"format\": \"other\", \"config\": {}}")]
    [TestCase("{\"format\": \"coinmonster.dca-config\"}")]
    public void ForeignFiles_AreRejectedWithAFormatException(string json)
        => Assert.That(() => DcaConfigExport.Read(json), Throws.TypeOf<FormatException>());

    [Test]
    public void ANewerSchemaVersion_IsRejectedWithAFormatException()
    {
        var json = DcaConfigExport.Write("x", TestData.Tv1(), null, ExportedAt)
            .Replace($"\"schemaVersion\": {DcaConfigSchema.CurrentVersion}", $"\"schemaVersion\": {DcaConfigSchema.CurrentVersion + 1}");

        Assert.That(() => DcaConfigExport.Read(json), Throws.TypeOf<FormatException>().With.InnerException.TypeOf<DcaConfigSchemaException>());
    }
}
