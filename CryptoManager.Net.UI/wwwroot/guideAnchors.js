
window.guideAnchors = {
    // Blazor WASM's global click interceptor (registered on `document`, see blazor.webassembly.js) resolves
    // hash-only hrefs ("#some-heading") against the page's <base href="/"> instead of the current URL, so a
    // click on a table-of-contents link was actually navigating to "/" (then redirected on to
    // /futures/dashboard for a logged-in user, see Home.razor) instead of just scrolling. Attaching our own
    // listener directly on the markdown container IN THE CAPTURE PHASE runs before that document-level
    // listener ever sees the event; stopPropagation there keeps it from reaching Blazor's handler at all, so
    // we can do a plain in-page scroll ourselves instead.
    //
    // Plain scrollIntoView({block:'start'}) aligns the heading with the true top of the scrollable viewport -
    // but MainLayout.razor pins a MudAppBar plus the symbol-ticker bar as `position: fixed` over that exact
    // spot (its own main content container compensates with "margin-top: 100px", see MainLayout.razor), so a
    // heading scrolled to y=0 renders right behind those opaque fixed bars - reported live as the heading
    // "scrolling out of the picture" at the top. scrollToHeading below scrolls to the same 100px-short
    // position instead, matching the offset the rest of the app already uses.
    HEADER_OFFSET: 100,

    scrollToHeading: function (target, smooth) {
        var y = target.getBoundingClientRect().top + window.pageYOffset - window.guideAnchors.HEADER_OFFSET;
        window.scrollTo({ top: y, behavior: smooth ? 'smooth' : 'auto' });
    },

    init: function (containerId) {
        var container = document.getElementById(containerId);
        if (!container || container.dataset.anchorsInit) return;
        container.dataset.anchorsInit = "1";

        container.addEventListener('click', function (e) {
            var a = e.target.closest('a');
            if (!a) return;
            var href = a.getAttribute('href');
            if (!href || href.charAt(0) !== '#' || href.length < 2) return;

            e.preventDefault();
            e.stopPropagation();

            var id = decodeURIComponent(href.substring(1));
            var target = document.getElementById(id);
            if (target) {
                window.guideAnchors.scrollToHeading(target, true);
                history.replaceState(null, '', href);
            }
        }, true);

        if (location.hash.length > 1) {
            var initialTarget = document.getElementById(decodeURIComponent(location.hash.substring(1)));
            if (initialTarget)
                window.guideAnchors.scrollToHeading(initialTarget, false);
        }
    }
};
