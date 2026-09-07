using Xunit;
using Mko.CryptoSeeker.DomainModel;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using CryptoExchange.Net.Authentication;
using OKX.Net.Objects.Public;
using Mko.CryptoSeeker.Test;
using Mko.Cryptoseeker.Services.RepositoryService;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;

namespace Mko.CryptoSeeker.DomainModel.Tests
{
    public class ApiCredentialTests
    {
        [Fact]
        public void WriteCredentials()
        {
            var c = TestHelper.GetAppConfiguration();

            var s = new RepositoryService(TestHelper.GetAppConfiguration());
            var m = new RepostitoryMessage<AppConfiguration>
            {
                ActionType = ActionTypeEnum.Save,
                DataType = DataTypeEnum.AppConfiguration,
                Data = c,
                Params = new Dictionary<string, object> { { "Filename", "AppConfig" } }
            };
            s.Execute(m);

        }
        
       
    }
}
