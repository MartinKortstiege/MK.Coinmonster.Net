using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.DomainModel
{
    /// <summary>
    /// Image urls for the coin
    /// </summary>
    public class ImageUrls
    {
        /// <summary>
        /// Gets or sets the URL for a small version of the image.
        /// </summary>
        public string? Small { get; set; }

        /// <summary>
        /// Gets or sets the URL for a large version of the image.
        /// </summary>
        public string? Large { get; set; }

        /// <summary>
        /// Gets or sets the URL for a thumbnail version of the image.
        /// </summary>
        public string? Thumb { get; set; }
    }
}

