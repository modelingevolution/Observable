const lists = new WeakMap();

class View {
    constructor(list, reader) {
        this.list = list;
        this.reader = reader;
        this.changes = new MutationObserver(() => this.layout());
        this.sizes = new ResizeObserver(() => this.layout());
        this.watched = new Set();
        this.offset = 0;
        this.top = 0;
        this.atEnd = false;
        this.disposed = false;
        this.scroll = () => {
            if (this.list.scrollTop !== this.top)
                this.measure(this.rows());
        };
        this.toggle = () => this.measure(this.rows());
        this.changes.observe(list, {
            subtree: true, childList: true, characterData: true,
            attributeFilter: ["data-live-end", "data-live-distance", "data-live-show", "data-live-landing"]
        });
        this.sizes.observe(list);
        list.addEventListener("scroll", this.scroll, { passive: true });
        list.addEventListener("toggle", this.toggle, true);
        this.layout();
    }

    rows() {
        return Array.from(this.list.querySelectorAll(":scope > [data-live-key]"));
    }

    // Restore before paint. Browser scroll anchoring is off so this adjustment happens only once.
    layout() {
        const list = this.list;
        if (this.disposed || !list.clientHeight)
            return;
        const rows = this.rows();
        for (const row of this.watched) {
            if (row.parentElement === list)
                continue;
            this.sizes.unobserve(row);
            this.watched.delete(row);
        }
        for (const row of rows) {
            if (this.watched.has(row))
                continue;
            this.watched.add(row);
            this.sizes.observe(row);
        }
        if (!rows.length) {
            this.show = this.anchor = this.place = undefined;
            return;
        }
        if (this.show !== list.dataset.liveShow) {
            this.show = list.dataset.liveShow;
            this.place = undefined;
            const landing = list.dataset.liveLanding;
            const target = rows.find(row => row.dataset.liveKey === landing);
            if (landing === "end")
                list.scrollTop = list.scrollHeight;
            else if (target)
                this.align(target);
            else
                list.scrollTop = 0;
        }
        else if (this.atEnd && list.dataset.liveEnd === "yes") {
            list.scrollTop = list.scrollHeight;
        }
        else {
            const row = rows.find(item => item.dataset.liveKey === this.anchor);
            if (row) {
                const moved = row.getBoundingClientRect().top - list.getBoundingClientRect().top - this.offset;
                // Even an unchanged write can stop an ongoing gesture.
                if (Math.abs(moved) >= 0.5)
                    list.scrollTop += moved;
            }
        }
        this.measure(rows);
    }

    measure(rows) {
        const list = this.list;
        if (this.disposed || !list.clientHeight || !rows.length)
            return;
        const top = list.getBoundingClientRect().top;
        const bottom = top + list.clientHeight;
        const distance = Number(list.dataset.liveDistance);
        this.top = list.scrollTop;
        this.atEnd = list.dataset.liveEnd === "yes" && list.scrollHeight - list.scrollTop - list.clientHeight <= 1;
        // Heights vary. Locate the first row whose bottom reaches each line in the viewport.
        const at = line => {
            let lo = 0, hi = rows.length - 1;
            while (lo < hi) {
                const mid = (lo + hi) >> 1;
                if (rows[mid].getBoundingClientRect().bottom > line)
                    hi = mid;
                else
                    lo = mid + 1;
            }
            return rows[lo];
        };
        const middle = at((top + bottom) / 2);
        this.anchor = middle.dataset.liveKey;
        this.offset = middle.getBoundingClientRect().top - top;
        const first = at(top - distance).dataset.liveKey;
        const last = at(bottom + distance).dataset.liveKey;
        const place = first + "/" + last + "/" + this.atEnd;
        if (place === this.place)
            return;
        this.place = place;
        this.reader.invokeMethodAsync("Moved", first, last, this.atEnd).catch(error => {
            if (this.disposed)
                return;
            this.place = undefined;
            throw error;
        });
    }

    align(row) {
        this.list.scrollTop += row.getBoundingClientRect().top - this.list.getBoundingClientRect().top;
    }

    scrollTo(token) {
        const rows = this.rows();
        const row = rows.find(item => item.dataset.liveKey === token);
        if (!row)
            return;
        this.align(row);
        this.measure(rows);
    }

    dispose() {
        this.disposed = true;
        this.changes.disconnect();
        this.sizes.disconnect();
        this.watched.clear();
        this.list.removeEventListener("scroll", this.scroll);
        this.list.removeEventListener("toggle", this.toggle, true);
    }
}

export function follow(list, reader) {
    lists.set(list, new View(list, reader));
}

export function scrollTo(list, token) {
    lists.get(list)?.scrollTo(token);
}

export function dispose(list) {
    lists.get(list)?.dispose();
    lists.delete(list);
}
