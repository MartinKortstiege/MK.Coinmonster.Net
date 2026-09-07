namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Provides a base class for common domain objects, offering a mechanism to associate an object with its original source.
    /// </summary>
    public class BaseCommonObject
    {
        /// <summary>
        /// Gets or sets the source object from which the current object's data is derived or associated.
        /// This property can be used to maintain a reference to the originating entity or context.
        /// </summary>
        public object SourceObject { get; set; } = null!;
    }
}

