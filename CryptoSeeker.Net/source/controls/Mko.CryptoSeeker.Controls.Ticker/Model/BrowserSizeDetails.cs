namespace Mko.CryptoSeeker.Controls.Ticker.Model
{
    /// <summary>
    /// Represents detailed information about the size of a browser window and the user's screen.
    /// This class encapsulates various dimensions typically used to understand the available
    /// display area for web content, distinguishing between the browser's viewport and the
    /// overall screen resolution.
    /// </summary>
    internal class BrowserSizeDetails
    {
        /// <summary>
        /// Gets or sets the inner width of the browser's content area (viewport) in pixels.
        /// This measurement typically excludes the browser's chrome, scrollbars, and toolbars,
        /// providing the usable horizontal space for rendering web content.
        /// </summary>
        public double InnerWidth { get; set; }
        /// <summary>
        /// Gets or sets the inner height of the browser's content area (viewport) in pixels.
        /// This measurement typically excludes the browser's chrome, scrollbars, and toolbars,
        /// providing the usable vertical space for rendering web content.
        /// </summary>
        public double InnerHeight { get; set; }
        /// <summary>
        /// Gets or sets the total width of the user's physical screen in pixels.
        /// This value represents the full horizontal resolution of the display device.
        /// </summary>
        public int ScreenWidth { get; set; }
        /// <summary>
        /// Gets or sets the total height of the user's physical screen in pixels.
        /// This value represents the full vertical resolution of the display device.
        /// </summary>
        public int ScreenHeight { get; set; }
    }
}

