using Xunit;
using Mko.CryptoSeeker.Services.TickerService;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mko.CryptoSeeker.Test;
using Binance.Net.Enums;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class SignalCheckServiceTests
    {
        [Fact()]
        public async void CheckBotStartAsyncTest()
        {
            var kl = TestHelper.LoadKlines("ASTRUSDT_04_00_00.json");
            var s = new SignalCheckService();
            var x = await s.CalcChecks(kl);

        }

        
    }
}