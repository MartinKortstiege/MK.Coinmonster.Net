/// <summary>
/// Represents a collection of results for various checks, mapping each check type to an integer value.
/// This class typically holds the outcomes or counts associated with different verification or evaluation processes.
/// </summary>
using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.DomainModel
{
    public class CheckResultEntries
    {
        /// <summary>
        /// Gets or sets a dictionary containing the results of various checks.
        /// </summary>
        /// <remarks>
        /// Each entry in the dictionary maps a <see cref="CheckEnum"/> value, representing a specific type of check,
        /// to an <see cref="int"/> value, which typically signifies a count, status code, or result for that check.
        /// </remarks>
        public Dictionary<CheckEnum, int> Checks = new Dictionary<CheckEnum, int>();
    }
}
