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
