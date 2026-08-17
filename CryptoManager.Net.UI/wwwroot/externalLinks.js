
window.externalLinks = {
    // Reusing the same named target per purpose (not "_blank") means a second click re-navigates the tab
    // the user already has TradingView/the exchange open in, instead of piling up new tabs and forcing a
    // fresh login each time.
    open: function (url, tabName) {
        window.open(url, tabName, "noopener");
    }
}
