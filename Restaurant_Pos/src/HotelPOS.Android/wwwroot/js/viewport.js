// Phase 22 P3: the tables page defaults to the list on phones (under 600 px) and to the floor map elsewhere.
// Phase 15: hotelposViewport.watch reports the window width to ViewportState each time a layout breakpoint is crossed
// (600 rail, 720 master-detail, 1024 two-pane builder), so the C# pages and responsive.css agree on the same numbers.
window.hotelposViewport = {
    isNarrow: function () {
        try { return window.matchMedia('(max-width: 599.98px)').matches; } catch { return false; }
    },
    _queries: [],
    watch: function (ref) {
        this.unwatch();
        var report = function () {
            try { ref.invokeMethodAsync('OnWidth', Math.round(window.innerWidth)); } catch { /* the page is gone */ }
        };
        [600, 720, 1024].forEach(function (px) {
            try {
                var q = window.matchMedia('(min-width: ' + px + 'px)');
                q.addEventListener('change', report);
                window.hotelposViewport._queries.push({ q: q, report: report });
            } catch { /* very old web view: stay on the phone layout */ }
        });
        return Math.round(window.innerWidth);
    },
    unwatch: function () {
        (this._queries || []).forEach(function (e) {
            try { e.q.removeEventListener('change', e.report); } catch { /* ignore */ }
        });
        this._queries = [];
    }
};

// AND-004: when a field gets focus the on-screen keyboard is about to shrink the web view (MainActivity pads the content
// view by the keyboard height); once it has finished, bring the field into the visible part of its scroll box.
document.addEventListener('focusin', function (e) {
    var t = e.target;
    if (!t || !/^(INPUT|TEXTAREA|SELECT)$/.test(t.tagName)) { return; }
    window.setTimeout(function () {
        try { t.scrollIntoView({ block: 'nearest', inline: 'nearest' }); } catch { /* ignore */ }
    }, 320);
});

// AND-005 follow-up: while the staff member has pinch-zoomed, the fixed-height bars and the sheet overlay would scroll off
// with the magnified page. The visual viewport's scale and position are published as CSS variables (responsive.css counter
// scales the bars to it) so the top bar, bottom bar and open sheets stay on screen. Not set at scale 1: nothing changes.
(function () {
    var vv = window.visualViewport;
    if (!vv) { return; }
    var root = document.documentElement;
    var apply = function () {
        try {
            var zoomed = vv.scale > 1.02;
            root.classList.toggle('vv-zoomed', zoomed);
            if (zoomed) {
                root.style.setProperty('--vv-s', String(vv.scale));
                root.style.setProperty('--vv-x', vv.offsetLeft + 'px');
                root.style.setProperty('--vv-top', vv.offsetTop + 'px');
                root.style.setProperty('--vv-bottom', (vv.offsetTop + vv.height - window.innerHeight) + 'px');
            }
        } catch { /* ignore */ }
    };
    vv.addEventListener('resize', apply);
    vv.addEventListener('scroll', apply);
})();
