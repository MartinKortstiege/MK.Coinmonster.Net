
window.chart = {
    show: function(symbol, container, includeDetails, studies, hideVolume) {
    new TradingView.widget(
        {
            "autosize": true,
            "symbol": symbol,
            "interval": "H",
            "timezone": "Etc/UTC",
            "theme": "dark",
            "style": "1",
            "locale": "en",
            "backgroundColor": "#161a1c",
            "enable_publishing": false,
            "hide_top_toolbar": true,
            "allow_symbol_change": false,
            "save_image": false,
            "container_id": container,
            "hide_legend": includeDetails,
            "details": includeDetails,
            // Optional - existing callers (ChartComponent/CompactSymbolComponent) don't pass this and keep
            // getting no preloaded studies, same as before.
            "studies": studies || [],
            // The widget adds its own Volume pane by default regardless of the "studies" list above -
            // "create_volume_indicator_by_default" is the actual switch for that (undocumented in the public
            // constructor param list, only found in the featureset reference). Only disabled when the caller
            // explicitly asks - existing callers don't pass this and keep today's default (Volume shown).
            "disabled_features": hideVolume ? ["create_volume_indicator_by_default"] : []
        }
    );
}
}