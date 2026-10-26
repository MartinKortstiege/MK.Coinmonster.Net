using CryptoManager.Net.Bots.Core;
using CryptoManager.Net.Bots.Market;

namespace CryptoManager.Net.Bots.Tests;

public class ArchivePlannerTests
{
    private static DateTime D(int year, int month, int day, int hour = 0) => new(year, month, day, hour, 0, 0, DateTimeKind.Utc);

    private static ArchiveFile M(int year, int month) => ArchiveFile.Month(D(year, month, 1));

    private static ArchiveFile Day(int year, int month, int day) => ArchiveFile.Day(D(year, month, day));

    [Test]
    public void ArchiveFile_CoversWholeUtcMonthsAndDays()
    {
        Assert.That(ArchiveFile.Month(D(2024, 2, 17, 13)).Range, Is.EqualTo(new TimeRange(D(2024, 2, 1), D(2024, 3, 1))), "leap February");
        Assert.That(ArchiveFile.Day(D(2026, 10, 25, 23)).Range, Is.EqualTo(new TimeRange(D(2026, 10, 25), D(2026, 10, 26))));
        Assert.That(ArchiveFile.Month(D(2026, 12, 5)).End, Is.EqualTo(D(2027, 1, 1)));
    }

    [Test]
    public void PlanFiles_TakesWholeMonthsForThePast_AndDaysForTheRunningMonth()
    {
        // Mid-August 2026 to 25 Oct 2026, running month October.
        var files = ArchivePlanner.PlanFiles([new TimeRange(D(2026, 8, 15, 6), D(2026, 10, 25))], D(2026, 10, 1));

        Assert.That(files.Take(2), Is.EqualTo(new[] { M(2026, 8), M(2026, 9) }), "August whole, although only its second half is missing");
        Assert.That(files.Skip(2), Is.EqualTo(Enumerable.Range(1, 24).Select(d => Day(2026, 10, d))), "1st-24th October as days");
    }

    [Test]
    public void PlanFiles_DeduplicatesAMonthTouchedByTwoMissingRanges()
    {
        var files = ArchivePlanner.PlanFiles([new TimeRange(D(2025, 3, 2), D(2025, 3, 5)), new TimeRange(D(2025, 3, 20), D(2025, 4, 2))], D(2026, 10, 1));

        Assert.That(files, Is.EqualTo(new[] { M(2025, 3), M(2025, 4) }));
    }

    [Test]
    public void PlanFiles_PartialDayAtTheEnd_IsOneDayFile()
    {
        var files = ArchivePlanner.PlanFiles([new TimeRange(D(2026, 10, 24, 12), D(2026, 10, 25, 1))], D(2026, 10, 1));

        Assert.That(files, Is.EqualTo(new[] { Day(2026, 10, 24), Day(2026, 10, 25) }));
    }

    [Test]
    public void MissingDays_OfAnIncompleteMonthFile_AreFetchedAsDays_ButNotTheDaysBeforeTheListing()
    {
        // June 2026 mark prices (seen live): every day but the 29th; a symbol listed on the 10th.
        static List<Candle> Days(params int[] days) => days.Select(d => new Candle(D(2026, 6, d, 12), 1m, 1m, 1m, 1m, 0m)).ToList();
        var june = M(2026, 6);

        Assert.That(ArchivePlanner.MissingDays(june, Days(Enumerable.Range(1, 30).Where(d => d != 29).ToArray()), D(2026, 10, 26)),
            Is.EqualTo(new[] { Day(2026, 6, 29) }));
        Assert.That(ArchivePlanner.MissingDays(june, Days(Enumerable.Range(10, 21).ToArray()), D(2026, 10, 26)), Is.Empty, "listed on the 10th");
        Assert.That(ArchivePlanner.MissingDays(june, Days(1, 2), D(2026, 6, 4)), Is.EqualTo(new[] { Day(2026, 6, 3) }), "only up to the archive's end");
        Assert.That(ArchivePlanner.MissingDays(june, [], D(2026, 10, 26)), Is.Empty);
    }

    [Test]
    public async Task FindEnd_IsTheEndOfTheNewestDailyFile()
    {
        var now = D(2026, 10, 26, 7);
        // Before ~08:30 UTC yesterday's file isn't there yet.
        var published = new HashSet<ArchiveFile> { Day(2026, 10, 24), Day(2026, 10, 23) };
        Assert.That(await ArchivePlanner.FindEndAsync(f => Task.FromResult(published.Contains(f)), now), Is.EqualTo(D(2026, 10, 25)));

        published.Add(Day(2026, 10, 25));
        Assert.That(await ArchivePlanner.FindEndAsync(f => Task.FromResult(published.Contains(f)), now), Is.EqualTo(D(2026, 10, 26)));

        Assert.That(await ArchivePlanner.FindEndAsync(_ => Task.FromResult(false), now), Is.Null, "no file in the last week - no archive");
    }

    [Test]
    public async Task FindFirst_SearchesTheMonths_WithFewRequests()
    {
        // BTCUSDT: listed 2019-09, but the archive starts with 2020-01.
        var asked = 0;
        Task<bool> Exists(ArchiveFile f)
        {
            asked++;
            return Task.FromResult(f.Kind == ArchiveFileKind.Month && f.Start >= D(2020, 1, 1) && f.Start < D(2026, 10, 1));
        }

        var first = await ArchivePlanner.FindFirstAsync(Exists, D(2019, 9, 1), D(2026, 10, 26));

        Assert.That(first, Is.EqualTo(M(2020, 1)));
        Assert.That(asked, Is.LessThanOrEqualTo(10), "binary search over 85 months");
    }

    [Test]
    public async Task FindFirst_PreviousMonthNotPublishedYet_SearchesFromTheMonthBefore()
    {
        // 1 November: October's file doesn't exist yet, September's does.
        static Task<bool> Exists(ArchiveFile f)
            => Task.FromResult(f.Kind == ArchiveFileKind.Month ? f.Start >= D(2023, 5, 1) && f.Start <= D(2026, 9, 1) : f.Start >= D(2023, 5, 1));

        Assert.That(await ArchivePlanner.FindFirstAsync(Exists, D(2019, 9, 1), D(2026, 11, 1)), Is.EqualTo(M(2023, 5)));
    }

    [Test]
    public async Task FindFirst_SymbolListedThisMonth_SearchesTheDays()
    {
        static Task<bool> Exists(ArchiveFile f) => Task.FromResult(f.Kind == ArchiveFileKind.Day && f.Start >= D(2026, 10, 12));

        Assert.That(await ArchivePlanner.FindFirstAsync(Exists, D(2019, 9, 1), D(2026, 10, 26)), Is.EqualTo(Day(2026, 10, 12)));
        Assert.That(await ArchivePlanner.FindFirstAsync(_ => Task.FromResult(false), D(2019, 9, 1), D(2026, 10, 26)), Is.Null);
    }
}

public class BinanceArchiveFormatTests
{
    [Test]
    public void Paths_FollowTheArchiveLayout()
    {
        var month = ArchiveFile.Month(new DateTime(2026, 9, 14, 0, 0, 0, DateTimeKind.Utc));
        var day = ArchiveFile.Day(new DateTime(2026, 10, 24, 0, 0, 0, DateTimeKind.Utc));

        Assert.That(BinanceArchiveFormat.KlinePath("BTCUSDT", month), Is.EqualTo("data/futures/um/monthly/klines/BTCUSDT/1m/BTCUSDT-1m-2026-09.zip"));
        Assert.That(BinanceArchiveFormat.KlinePath("BTCUSDT", day), Is.EqualTo("data/futures/um/daily/klines/BTCUSDT/1m/BTCUSDT-1m-2026-10-24.zip"));
        Assert.That(BinanceArchiveFormat.KlinePath("BTCUSDT", day, ArchivePrice.Mark),
            Is.EqualTo("data/futures/um/daily/markPriceKlines/BTCUSDT/1m/BTCUSDT-1m-2026-10-24.zip"));
        Assert.That(BinanceArchiveFormat.FundingPath("NEARUSDT", month.Start.AddDays(3)),
            Is.EqualTo("data/futures/um/monthly/fundingRate/NEARUSDT/NEARUSDT-fundingRate-2026-09.zip"));
    }

    [Test]
    public void ParseKlines_WithHeader_AsInNewerFiles()
    {
        // First lines of BTCUSDT-1m-2026-09.csv (downloaded 2026-10-25).
        const string csv = "open_time,open,high,low,close,volume,close_time,quote_volume,count,taker_buy_volume,taker_buy_quote_volume,ignore\r\n" +
                           "1788220800000,78549.60,78549.60,78519.70,78519.70,93.848,1788220859999,7370054.72220,1577,62.446,4903956.43270,0\r\n" +
                           "1788220860000,78519.70,78530.00,78500.10,78510.00,12.5,1788220919999,981234.5,300,6.2,486000.1,0\r\n";

        var candles = BinanceArchiveFormat.ParseKlines(csv);

        Assert.That(candles, Has.Count.EqualTo(2));
        Assert.That(candles[0].OpenTime, Is.EqualTo(new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.That(candles[0].Open, Is.EqualTo(78549.60m));
        Assert.That(candles[0].High, Is.EqualTo(78549.60m));
        Assert.That(candles[0].Low, Is.EqualTo(78519.70m));
        Assert.That(candles[0].Close, Is.EqualTo(78519.70m));
        Assert.That(candles[0].Volume, Is.EqualTo(93.848m));
        Assert.That(candles[1].OpenTime, Is.EqualTo(new DateTime(2026, 9, 1, 0, 1, 0, DateTimeKind.Utc)));
    }

    [Test]
    public void ParseKlines_WithoutHeader_AsIn2020Files()
    {
        const string csv = "1577836800000,7189.43,7190.52,7177,7182.44,246.092,1577836859999,1767430.16121,336,46.630,334813.19820,0\n";

        var candle = BinanceArchiveFormat.ParseKlines(csv).Single();

        Assert.That(candle.OpenTime, Is.EqualTo(new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.That(candle.Low, Is.EqualTo(7177m));
    }

    [Test]
    public void ParseKlines_MicrosecondTimestamps_AreRecognized()
    {
        const string csv = "1788220800000000,1,2,0.5,1.5,10,1788220859999999,0,0,0,0,0\n";

        Assert.That(BinanceArchiveFormat.ParseKlines(csv).Single().OpenTime, Is.EqualTo(new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)));
    }

    [Test]
    public void ParseKlines_RejectsForeignContent()
    {
        Assert.Throws<FormatException>(() => BinanceArchiveFormat.ParseKlines("<Error><Code>NoSuchKey</Code></Error>"));
        Assert.Throws<FormatException>(() => BinanceArchiveFormat.ParseKlines("1788220800000,1,2\n"));
    }

    [Test]
    public void ParseFunding_CutsTheCalcTimeToWholeSeconds()
    {
        // First lines of BTCUSDT-fundingRate-2026-09.csv: calc_time lies a few ms after the settlement.
        const string csv = "calc_time,funding_interval_hours,last_funding_rate\n" +
                           "1788220800005,8,0.00008482\n" +
                           "1788249600002,8,-0.00001234\n";

        var points = BinanceArchiveFormat.ParseFunding(csv);

        Assert.That(points, Has.Count.EqualTo(2));
        Assert.That(points[0].Time, Is.EqualTo(new DateTime(2026, 9, 1, 0, 0, 0, DateTimeKind.Utc)));
        Assert.That(points[0].Rate, Is.EqualTo(0.00008482m));
        Assert.That(points[1].Time, Is.EqualTo(new DateTime(2026, 9, 1, 8, 0, 0, DateTimeKind.Utc)));
        Assert.That(points[1].Rate, Is.EqualTo(-0.00001234m));
    }

    [Test]
    public void ParseChecksum_ReadsTheHashOfTheChecksumFile()
    {
        const string text = "E1A821B5BF6B48D57DA01C3E390B8A467A698155DEF5C18C2C63C0EB044A3247  BTCUSDT-1m-2026-09.zip\n";

        Assert.That(BinanceArchiveFormat.ParseChecksum(text), Is.EqualTo("e1a821b5bf6b48d57da01c3e390b8a467a698155def5c18c2c63c0eb044a3247"));
        Assert.That(BinanceArchiveFormat.ParseChecksum("not a checksum"), Is.Null);
        Assert.That(BinanceArchiveFormat.ParseChecksum(string.Empty), Is.Null);
    }
}
