using Xunit;
using Mko.CryptoSeeker.Services.TickerService;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Mko.CryptoSeeker.Test;
using Binance.Net.Enums;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;
using Mko.CryptoSeeker.DomainModel;

namespace Mko.CryptoSeeker.Services.TickerService.Tests
{
    public class AppConfigurationTests
    {
        [Fact()]
        public async void WriteAppconfig()
        {
            var a = TestHelper.GetAppConfiguration();
            //Write appconfig to file
            var s = new RepositoryService(a);
            var m = new RepostitoryMessage<AppConfiguration>
            {
                ActionType = ActionTypeEnum.Save,
                DataType = DataTypeEnum.AppConfiguration,
                Data = a,
                Params = new Dictionary<string, object> { { "Filename", "Mko.CryptoSeeker" } }
            };
            s.Execute(m);

        }

        
    }
}