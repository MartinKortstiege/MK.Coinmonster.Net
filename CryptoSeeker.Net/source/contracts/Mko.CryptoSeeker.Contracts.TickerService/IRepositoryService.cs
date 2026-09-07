using Mko.CryptoSeeker.DomainModel.Messages.ExchangeRestClient;
using Mko.CryptoSeeker.DomainModel.Messages.Repository;

namespace Mko.Cryptoseeker.Contracts
{
    /// <summary>
    /// Defines a contract for a service that interacts with a repository to perform various data operations.
    /// </summary>
    /// <remarks>
    /// This interface provides a generic mechanism to execute repository messages,
    /// abstracting the underlying data access logic and facilitating a clean separation of concerns.
    /// </remarks>
    public interface IRepositoryService
    {
        /// <summary>
        /// Executes a specified repository message asynchronously and returns the result of the operation.
        /// </summary>
        /// <typeparam name="T">The type of the expected return value from the repository operation defined by the message.</typeparam>
        /// <param name="message">The repository message containing the operation details and any necessary data for execution.</param>
        /// <returns>
        /// A <see cref="Task{T}"/> representing the asynchronous operation.
        /// The task resolves to an instance of <typeparamref name="T"/> upon successful completion,
        /// which is the result of the repository operation.
        /// </returns>
        /// <exception cref="ArgumentNullException">Thrown if the <paramref name="message"/> is null.</exception>
        /// <remarks>
        /// This method serves as a unified entry point for all repository interactions.
        /// The specific data access operation performed depends on the concrete type and content
        /// of the <paramref name="message"/> provided.
        /// </remarks>
        Task<T> Execute<T>(RepostitoryMessage<T> message);

    }
}
