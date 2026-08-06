using CryptoExchange.Net.SharedApis;
using CryptoManager.Net.Copytrading.Simulator;
using CryptoManager.Net.Database.Models;
using NUnit.Framework;

namespace CryptoManager.Net.Server.Tests.Copytrading.Simulator
{
    public class SimulatorPlanCsvTests
    {
        private const string Header = "SequenceNumber,Timestamp,EventType,Symbol,BaseAsset,QuoteAsset,PositionSide,Qty,Price,ExchangeOrderId";

        private static SimulatorPlanCsvResult Parse(string csv)
        {
            using var reader = new StringReader(csv);
            return SimulatorPlanCsv.Parse(reader);
        }

        [Test]
        public void Parse_ValidPlan_ReturnsEntriesInFileOrderWithNoErrors()
        {
            var csv = Header + "\n" +
                "1,2026-01-01T00:00:00Z,Entry,BTCUSDT,BTC,USDT,Long,1.5,50000,order-1\n" +
                "2,2026-01-01T01:00:00Z,Exit,BTCUSDT,BTC,USDT,Long,1.5,55000,order-2\n";

            var result = Parse(csv);

            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Entries, Has.Count.EqualTo(2));
            Assert.That(result.Entries[0].EventType, Is.EqualTo(SimulatorPlanEventType.Entry));
            Assert.That(result.Entries[0].PositionSide, Is.EqualTo(SharedPositionSide.Long));
            Assert.That(result.Entries[0].Qty, Is.EqualTo(1.5m));
            Assert.That(result.Entries[1].EventType, Is.EqualTo(SimulatorPlanEventType.Exit));
            Assert.That(result.Entries[1].ExchangeOrderId, Is.EqualTo("order-2"));
        }

        [Test]
        public void Parse_QuotedFieldWithEmbeddedComma_ParsesCorrectly()
        {
            // A hand-edited Symbol/Name shouldn't normally contain a comma, but the parser must not corrupt
            // column alignment if one sneaks in via a quoted field - proves the RFC4180 quote-awareness works.
            var csv = Header + "\n" +
                "1,2026-01-01T00:00:00Z,Entry,\"BTC,USDT\",BTC,USDT,Long,1,50000,order-1\n";

            var result = Parse(csv);

            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Entries[0].Symbol, Is.EqualTo("BTC,USDT"));
        }

        [Test]
        public void Parse_WrongHeader_ReturnsErrorAndNoEntries()
        {
            var csv = "Wrong,Header\n1,2\n";

            var result = Parse(csv);

            Assert.That(result.Entries, Is.Empty);
            Assert.That(result.Errors, Has.Count.EqualTo(1));
        }

        [Test]
        public void Parse_DuplicateExchangeOrderId_RejectsTheSecondRowOnly()
        {
            var csv = Header + "\n" +
                "1,2026-01-01T00:00:00Z,Entry,BTCUSDT,BTC,USDT,Long,1,50000,dup\n" +
                "2,2026-01-01T01:00:00Z,Exit,BTCUSDT,BTC,USDT,Long,1,55000,dup\n";

            var result = Parse(csv);

            Assert.That(result.Entries, Has.Count.EqualTo(1));
            Assert.That(result.Errors, Has.Count.EqualTo(1));
            Assert.That(result.Errors[0], Does.Contain("duplicate"));
        }

        [TestCase("Sideways")] // invalid EventType
        public void Parse_InvalidEventType_RejectsRowWithError(string invalidEventType)
        {
            var csv = Header + "\n" +
                $"1,2026-01-01T00:00:00Z,{invalidEventType},BTCUSDT,BTC,USDT,Long,1,50000,order-1\n";

            var result = Parse(csv);

            Assert.That(result.Entries, Is.Empty);
            Assert.That(result.Errors, Has.Count.EqualTo(1));
            Assert.That(result.Errors[0], Does.Contain("EventType"));
        }

        [Test]
        public void Parse_NegativeQty_RejectsRowWithError()
        {
            var csv = Header + "\n" +
                "1,2026-01-01T00:00:00Z,Entry,BTCUSDT,BTC,USDT,Long,-1,50000,order-1\n";

            var result = Parse(csv);

            Assert.That(result.Entries, Is.Empty);
            Assert.That(result.Errors, Has.Count.EqualTo(1));
            Assert.That(result.Errors[0], Does.Contain("Qty"));
        }

        [Test]
        public void Parse_UnmatchedEntryWithNoExit_IsNotAnErrorOnItsOwn()
        {
            // A still-open position at export time is legitimate, not a validation failure - see the class
            // doc comment's "reconciliation caveat".
            var csv = Header + "\n" +
                "1,2026-01-01T00:00:00Z,Entry,BTCUSDT,BTC,USDT,Long,1,50000,order-1\n";

            var result = Parse(csv);

            Assert.That(result.Errors, Is.Empty);
            Assert.That(result.Entries, Has.Count.EqualTo(1));
        }

        [Test]
        public void Parse_EmptyFile_ReturnsError()
        {
            var result = Parse("");

            Assert.That(result.Entries, Is.Empty);
            Assert.That(result.Errors, Has.Count.EqualTo(1));
        }
    }
}
