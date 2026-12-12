using System;
using RestSharp;

/// <summary>
/// Represents a component responsible for interacting with cryptocurrency market data APIs.
/// This class is designed to retrieve and potentially process data related to various
/// cryptocurrencies, such as market capitalization, prices, and trading volumes.
/// </summary>
namespace Mko.CryptoSeeker.Console
{
    internal class coinmarket
    {
        /// <summary>
        /// Reads and processes cryptocurrency market data from an external source.
        /// <para>
        /// Note: The implementation logic for fetching data using an API client is currently commented out.
        /// If uncommented, this method would typically make an HTTP request to a cryptocurrency market API
        /// (e.g., CoinGecko) to retrieve information on a specified number of top coins.
        /// </para>
        /// </summary>
        /// <remarks>
        /// The commented-out code suggests an attempt to fetch the top 300 coins by market cap
        /// using the CoinGecko API and RestSharp.
        /// </remarks>
        public void ReadData()
        {
            //var client = new RestClient("https://api.coingecko.com/api/v3/coins/markets");
            //var request = new RestRequest(Method.Get);
            //request.AddHeader("Accepts", "application/json");

            //// Set the parameters to get the top 300 coins
            //request.AddParameter("vs_currency", "usd");
            //request.AddParameter("order", "market_cap_desc");
            //request.AddParameter("per_page", "300");
            //request.AddParameter("page", "1");

            //IRestResponse response = client.Execute(request);
            //Console.WriteLine(response.Content);
        }

    }
}

