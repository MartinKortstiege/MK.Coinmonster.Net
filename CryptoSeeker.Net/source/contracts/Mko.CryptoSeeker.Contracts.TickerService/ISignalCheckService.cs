using Mko.CryptoSeeker.DomainModel;
using Mko.CryptoSeeker.DomainModel;

/// <summary>
/// Defines the contract for a service that calculates signal checks based on cryptocurrency candle data.
/// </summary>
/// <remarks>
/// This service is responsible for analyzing historical or real-time candle data to identify
/// specific market signals or conditions that may be relevant for trading strategies.
/// </remarks>
namespace Mko.CryptoSeeker.Contracts
{
    public interface ISignalCheckService
    {
        /// <summary>
        /// Calculates a set of signal check results based on an array of candlestick data.
        /// </summary>
        /// <param name="klines">An array of <see cref="Candle"/> objects representing the candlestick data
        /// to be analyzed for signals. Each candle typically contains open, high, low, close prices,
        /// and volume for a specific time interval.</param>
        /// <returns>
        /// A <see cref="Task{TResult}"/> that represents the asynchronous operation.
        /// The task result is an <see cref="IEnumerable{T}"/> of <see cref="CheckResult"/>,
        /// where each <see cref="CheckResult"/> describes a detected signal or condition.
        /// </returns>
        /// <remarks>
        /// Implementations of this method should perform the necessary calculations and logic
        /// to derive meaningful signals from the provided candle data.
        /// The method is asynchronous to support potentially long-running computations.
        /// </remarks>
        /// <exception cref="ArgumentNullException">Thrown if <paramref name="klines"/> is null.</exception>
        /// <exception cref="ArgumentException">Thrown if <paramref name="klines"/> is empty or contains invalid candle data.</exception>
        Task<IEnumerable<CheckResult>> CalcChecks(Candle[] klines);
    }
}
