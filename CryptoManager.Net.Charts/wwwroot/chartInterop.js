// JS isolation module for CryptoManager.Net.Charts - loaded via IJSRuntime.InvokeAsync<IJSObjectReference>
// ("import", "./_content/CryptoManager.Net.Charts/chartInterop.js"), so it works in both host apps
// (CryptoSeeker.Net's MAUI BlazorWebView, CryptoManager.Net.UI's WASM) without either needing to add a
// <script> tag to their own index.html.
//
// This exists because lightweight-charts' own AutoSize (a ResizeObserver on its container) has not proven
// reliable inside MAUI's BlazorWebView in the past (same class of issue already hit with ApexCharts'
// OnMounted/OnUpdated timing) - so TradingChartPage additionally measures its container explicitly and
// calls ChartComponent.Resize() as a fallback, rather than trusting AutoSize alone.
//
// This used to listen to the DOM "resize" event on `window`, but that only fires when the WebView2
// viewport itself changes size in a way the browser recognizes as a viewport resize. A native host-window
// maximize/fullscreen toggle (e.g. double-clicking the title bar on Windows) resizes the WebView2 control
// from the *outside*, and was reported live as not reliably producing a "resize" event in time - the chart
// stayed its old size while the rest of the window used the new area. A ResizeObserver watching the actual
// chart container element directly is keyed to real layout box changes regardless of what caused them, so
// it catches this case too.

let resizeObserver = null;

export function getElementRect(id) {
    const el = document.getElementById(id);
    if (!el) {
        return { width: 0, height: 0 };
    }
    const rect = el.getBoundingClientRect();
    return { width: rect.width, height: rect.height, left: rect.left, top: rect.top };
}

export function onResize(id, dotNetRef, methodName) {
    offResize();
    const el = document.getElementById(id);
    if (!el) {
        return;
    }

    resizeObserver = new ResizeObserver(() => dotNetRef.invokeMethodAsync(methodName));
    resizeObserver.observe(el);
}

export function offResize() {
    if (resizeObserver) {
        resizeObserver.disconnect();
        resizeObserver = null;
    }
}

// LightweightCharts.Blazor's own IPaneApi.GetHeight()/IChartApiBase.PaneSize() both declare an int return
// type, but the underlying JS pane height is a plain floating-point number (lightweight-charts computes
// sub-pixel pane heights internally) - confirmed live via the exact error those calls throw:
// "The JSON value could not be converted to System.Int32. Path: $.height".
//
// IJsObjectWrapper.JsObjectReference for a pane is NOT the raw lightweight-charts pane object - confirmed
// live (own keys: [__uniqueJavascriptId]) it's just an opaque handle. LightweightCharts.Blazor's own
// bundled JS (lightweight-charts.scripts.js) resolves these itself via a global
// window.lightweightChartsBlazor.getStoredReference(handle) lookup into its own storedReferencesMap before
// ever calling a method on it - every C# method in the library (including the broken int-typed GetHeight())
// goes through window.lightweightChartsBlazor.lightweightChartsInvoke(target, method, replaceDelegates, ...args)
// to do this. Calling that exact same global dispatcher ourselves correctly resolves the real pane object
// and returns its height as a plain JS number - unlike GetHeight()'s own C# wrapper, nothing here forces it
// through .NET's strict Int32 converter, so the fractional value deserializes fine as a double.
export async function getPaneHeight(paneRef) {
    return await window.lightweightChartsBlazor.lightweightChartsInvoke(paneRef, "getHeight", false);
}

// Pane proportions as stretch factors (same dispatcher as above - the C# wrapper has no SetStretchFactor):
// lightweight-charts divides the panes' space in proportion to them. setHeight() on one pane rescales all the
// others, so several heights set one after another left only the last one as intended.
export async function setPaneStretchFactors(paneRefs, factors) {
    for (let i = 0; i < paneRefs.length; i++) {
        await window.lightweightChartsBlazor.lightweightChartsInvoke(paneRefs[i], "setStretchFactor", false, factors[i]);
    }
}

// Drag-to-resize for the watchlist column and, below it, the symbol info panel - mirrors how
// lightweight-charts' own pane-height dividers behave: the drag itself is handled entirely here (direct
// style.width/height mutation, no per-pixel round trip to .NET) for immediate, jank-free visual feedback,
// and .NET is only told the final size once on pointerup (TradingChartPage persists that into
// ChartDisplaySettings from there - the same "read back whatever the user last dragged it to" approach
// already used for pane heights). Keyed by handleId (a Map, not a single module-level variable) since the
// watchlist-width handle and the info-panel-height handle are both active at the same time.
const dragResizeHandlers = new Map();

function setupDragResize(handleId, targetId, dotNetRef, methodName, min, max, axis) {
    teardownDragResize(handleId);

    const handle = document.getElementById(handleId);
    const target = document.getElementById(targetId);
    if (!handle || !target) {
        return;
    }

    const isX = axis === 'x';

    const onPointerDown = (downEvent) => {
        handle.setPointerCapture(downEvent.pointerId);
        const startPos = isX ? downEvent.clientX : downEvent.clientY;
        const rect = target.getBoundingClientRect();
        const startSize = isX ? rect.width : rect.height;

        const onPointerMove = (moveEvent) => {
            // The handle sits BEFORE the target in document order (to its left for a column, above it for a
            // row) - dragging away from the target grows it, dragging toward it shrinks it, so delta is
            // subtracted, not added.
            const pos = isX ? moveEvent.clientX : moveEvent.clientY;
            const delta = pos - startPos;
            const newSize = Math.min(max, Math.max(min, startSize - delta));
            if (isX) {
                target.style.width = newSize + 'px';
            } else {
                target.style.height = newSize + 'px';
            }
        };

        const onPointerUp = () => {
            handle.removeEventListener('pointermove', onPointerMove);
            handle.removeEventListener('pointerup', onPointerUp);
            const finalRect = target.getBoundingClientRect();
            dotNetRef.invokeMethodAsync(methodName, isX ? finalRect.width : finalRect.height);
        };

        handle.addEventListener('pointermove', onPointerMove);
        handle.addEventListener('pointerup', onPointerUp, { once: true });
    };

    handle.addEventListener('pointerdown', onPointerDown);
    dragResizeHandlers.set(handleId, { handle, listener: onPointerDown });
}

function teardownDragResize(handleId) {
    const entry = dragResizeHandlers.get(handleId);
    if (entry) {
        entry.handle.removeEventListener('pointerdown', entry.listener);
        dragResizeHandlers.delete(handleId);
    }
}

export function setupColumnResize(handleId, targetId, dotNetRef, methodName, minWidth, maxWidth) {
    setupDragResize(handleId, targetId, dotNetRef, methodName, minWidth, maxWidth, 'x');
}

export function teardownColumnResize(handleId) {
    teardownDragResize(handleId);
}

export function setupRowResize(handleId, targetId, dotNetRef, methodName, minHeight, maxHeight) {
    setupDragResize(handleId, targetId, dotNetRef, methodName, minHeight, maxHeight, 'y');
}

export function teardownRowResize(handleId) {
    teardownDragResize(handleId);
}
