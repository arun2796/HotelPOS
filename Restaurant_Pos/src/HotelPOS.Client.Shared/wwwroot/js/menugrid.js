// Windowed order-builder menu: reports how many card columns fit in the grid element, and how tall one row of cards is, each time
// its width (or the layout breakpoint) changes. Both come from the grid's CSS (--menu-card-min, --menu-gap, --menu-row-px) so the
// phone's compact rows and the tablet's picture cards each give Blazor's Virtualize the row height the CSS really draws.
window.hotelposMenuGrid = {
    _watchers: new Map(),
    _layout: function (el) {
        var cs = getComputedStyle(el);
        var min = parseFloat(cs.getPropertyValue('--menu-card-min')) || 150;
        var gap = parseFloat(cs.getPropertyValue('--menu-gap')) || 10;
        var rowHeight = Math.round(parseFloat(cs.getPropertyValue('--menu-row-px'))) || 176;
        var width = el.clientWidth;
        return { columns: Math.max(1, Math.floor((width + gap) / (min + gap))), rowHeight: rowHeight };
    },
    watch: function (el, ref) {
        this.unwatch(el);
        var last = '';
        var report = function () {
            var l = window.hotelposMenuGrid._layout(el);
            var key = l.columns + 'x' + l.rowHeight;
            if (key !== last) {
                last = key;
                try { ref.invokeMethodAsync('OnLayout', l.columns, l.rowHeight); } catch { /* the page is gone */ }
            }
        };
        var observer = null;
        try {
            observer = new ResizeObserver(report);
            observer.observe(el);
        } catch { /* very old web view: the first measure stays */ }
        this._watchers.set(el, observer);
        var first = this._layout(el);
        last = first.columns + 'x' + first.rowHeight;
        return first;
    },
    unwatch: function (el) {
        var observer = this._watchers.get(el);
        if (observer) { observer.disconnect(); }
        this._watchers.delete(el);
    }
};
