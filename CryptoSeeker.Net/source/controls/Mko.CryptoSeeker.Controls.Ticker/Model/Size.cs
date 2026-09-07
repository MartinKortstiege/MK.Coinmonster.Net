using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Mko.CryptoSeeker.Controls.Ticker.Model
{
    /// <summary>
    /// Represents a two-dimensional size with integer width and height components.
    /// This structure is commonly used to define the dimensions of graphical elements or regions.
    /// </summary>
    internal class Size
    {
        /// <summary>
        /// Gets or sets the width component of the size.
        /// </summary>
        /// <value>An integer representing the width.</value>
        public int Width { get; set; }
        /// <summary>
        /// Gets or sets the height component of the size.
        /// </summary>
        /// <value>An integer representing the height.</value>
        public int Height { get; set; }
    }
}

