using Mko.CryptoSeeker.DomainModel.Enums;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Represents the definition of a specific check or validation within the crypto seeker domain.
    /// This class combines a unique identifier, a descriptive name, an associated indicator type,
    /// and a detailed explanation of what the check evaluates.
    /// </summary>
    public class CheckDefinition
    {
        /// <summary>
        /// Gets or sets the unique identifier for the check.
        /// This key provides a programmatic way to reference a specific check definition.
        /// </summary>
        public CheckEnum Key {  get; set; }
        /// <summary>
        /// Gets or sets the human-readable name of the check.
        /// This name is typically used for display purposes in user interfaces or reports.
        /// </summary>
        public string Name { get; set; }
        /// <summary>
        /// Gets or sets a detailed description of what the check evaluates or signifies.
        /// This description provides comprehensive information about the check's purpose and criteria.
        /// </summary>
        public string Description { get; set; }
        /// <summary>
        /// Gets or sets the type of indicator associated with the check.
        /// This specifies how the check's result should be interpreted or categorized.
        /// </summary>
        public IndicatorTypeEnum IndicatorType { get; set; }


        /// <summary>
        /// Initializes a new instance of the <see cref="CheckDefinition"/> class with specified details.
        /// </summary>
        /// <param name="key">The unique identifier for the check.</param>
        /// <param name="name">The human-readable name of the check.</param>
        /// <param name="indicatorType">The type of indicator associated with the check.</param>
        /// <param name="description">A detailed description of what the check evaluates or signifies.</param>
        public CheckDefinition(CheckEnum key, string name, IndicatorTypeEnum indicatorType, string description)
        {
            Key = key;
            Name = name;
            IndicatorType = indicatorType;
            Description = description;

        }

    }
}

