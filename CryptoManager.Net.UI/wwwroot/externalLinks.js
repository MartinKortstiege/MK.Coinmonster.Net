
window.externalLinks = {
    // Reusing the same named target per purpose (not "_blank") means a second click re-navigates the tab
    // the user already has TradingView/the exchange open in, instead of piling up new tabs and forcing a
    // fresh login each time. Deliberately no "noopener": browsers place a noopener'd window in its own,
    // unrelated browsing context group, so it can never be found by name again on a later call - every click
    // silently opened a brand new tab instead of reusing one. The resulting window.opener reference to
    // trusted, hardcoded destinations (TradingView, the exchange sites) is an acceptable trade-off for this.
    open: function (url, tabName) {
        window.open(url, tabName);
    }
}
