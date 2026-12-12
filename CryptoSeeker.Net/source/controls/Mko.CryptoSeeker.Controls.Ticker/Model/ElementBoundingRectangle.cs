namespace Mko.CryptoSeeker.Controls.Ticker.Model
{
    /// <summary>
    /// Represents the bounding rectangle of a UI element, defining its position and dimensions.
    /// </summary>
    /// <remarks>
    /// This class provides properties for the top-left corner, width, height, and
    /// derived edge coordinates of a rectangular area. It is typically used to store
    /// layout information for visual elements.
    /// </remarks>
    internal class ElementBoundingRectangle
    {
        /// <summary>
        /// Gets or sets the X-coordinate of the top-left corner of the bounding rectangle.
        /// </summary>
        public double X { get; set; }
        /// <summary>
        /// Gets or sets the Y-coordinate of the top-left corner of the bounding rectangle.
        /// </summary>
        public double Y { get; set; }
        /// <summary>
        /// Gets or sets the width of the bounding rectangle.
        /// </summary>
        /// <value>The width of the rectangle, typically a non-negative value.</value>
        public double Width { get; set; }
        /// <summary>
        /// Gets or sets the height of the bounding rectangle.
        /// </summary>
        /// <value>The height of the rectangle, typically a non-negative value.</value>
        public double Height { get; set; }
        /// <summary>
        /// Gets or sets the Y-coordinate of the top edge of the bounding rectangle.
        /// </summary>
        /// <remarks>
        /// This property typically corresponds to the <see cref="Y"/> coordinate.
        /// </remarks>
        public double Top { get; set; }
        /// <summary>
        /// Gets or sets the X-coordinate of the right edge of the bounding rectangle.
        /// </summary>
        /// <remarks>
        /// This property typically corresponds to <c>X + Width</c>.
        /// </remarks>
        public double Right { get; set; }
        /// <summary>
        /// Gets or sets the Y-coordinate of the bottom edge of the bounding rectangle.
        /// </summary>
        /// <remarks>
        /// This property typically corresponds to <c>Y + Height</c>.
        /// </remarks>
        public double Bottom { get; set; }
        /// <summary>
        /// Gets or sets the X-coordinate of the left edge of the bounding rectangle.
        /// </summary>
        /// <remarks>
        /// This property typically corresponds to the <see cref="X"/> coordinate.
        /// </remarks>
        public double Left { get; set; }
    }
}

