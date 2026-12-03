// Windowed order-builder menu: reports how many card columns fit in the grid element, each time its width changes.
// The page chunks the dishes into rows of that many cards and lets Blazor's Virtualize build only the rows near the viewport.
window.hotelposMenuGrid = {
    _watchers: new Map(),
    _columns: function (el) {
        var cs = getComputedStyle(el);
        var min = parseFloat(cs.getPropertyValue('--menu-card-min')) || 150;
        var gap = parseFloat(cs.getPropertyValue('--menu-gap')) || 10;
        var width = el.clientWidth;
        return Math.max(1, Math.floor((width + gap) / (min + gap)));
    },
    watch: function (el, ref) {
        this.unwatch(el);
        var last = 0;
        var report = function () {
            var n = window.hotelposMenuGrid._columns(el);
            if (n !== last) {
                last = n;
                try { ref.invokeMethodAsync('OnColumns', n); } catch { /* the page is gone */ }
            }
        };
        var observer = null;
        try {
            observer = new ResizeObserver(report);
            observer.observe(el);
        } catch { /* very old web view: the first measure stays */ }
        this._watchers.set(el, observer);
        return this._columns(el);
    },
    unwatch: function (el) {
        var observer = this._watchers.get(el);
        if (observer) { observer.disconnect(); }
        this._watchers.delete(el);
    }
};
