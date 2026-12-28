(() => {
    const selectors = [
        '.positions-table-wrap',
        '.tracked-stocks-table-wrap',
        '.orders-table-wrap',
        '.transactions-table-wrap',
        '.index-constituents-table-wrap',
        '.indices-table-wrap',
        '.financial-metrics-table-wrap',
        '.fundamentals-table-wrap',
        '.system-runs-table-wrap'
    ];
    const mirrors = new Map();
    let timer = null;

    function createEntry(wrap) {
        const mirror = document.createElement('div');
        mirror.className = 'table-hscroll';
        mirror.innerHTML = '<div class="table-hscroll-inner"></div>';

        const entry = { mirror, onMirrorScroll: null, onWrapScroll: null };
        entry.onMirrorScroll = () => {
            if (wrap.scrollLeft !== mirror.scrollLeft) wrap.scrollLeft = mirror.scrollLeft;
        };
        entry.onWrapScroll = () => {
            if (mirror.scrollLeft !== wrap.scrollLeft) mirror.scrollLeft = wrap.scrollLeft;
        };

        mirror.addEventListener('scroll', entry.onMirrorScroll);
        wrap.addEventListener('scroll', entry.onWrapScroll);
        wrap.parentElement.insertBefore(mirror, wrap);
        mirrors.set(wrap, entry);
        return entry;
    }

    function removeEntry(wrap, entry) {
        wrap.removeEventListener('scroll', entry.onWrapScroll);
        entry.mirror.removeEventListener('scroll', entry.onMirrorScroll);
        if (entry.mirror.isConnected) entry.mirror.remove();
        mirrors.delete(wrap);
    }

    function syncMirrors() {
        timer = null;
        const activeWraps = new Set(document.querySelectorAll(selectors.join(',')));

        for (const [wrap, entry] of mirrors) {
            if (!wrap.isConnected || !activeWraps.has(wrap) || !wrap.parentElement) {
                removeEntry(wrap, entry);
            }
        }

        for (const wrap of activeWraps) {
            let entry = mirrors.get(wrap);
            if (!entry) {
                entry = createEntry(wrap);
            } else if (!entry.mirror.isConnected
                || entry.mirror.parentElement !== wrap.parentElement
                || entry.mirror.nextSibling !== wrap) {
                wrap.parentElement.insertBefore(entry.mirror, wrap);
            }

            const mirror = entry.mirror;
            const inner = mirror.firstElementChild;
            const overflowing = wrap.scrollWidth > wrap.clientWidth + 1;
            mirror.hidden = !overflowing;
            if (overflowing) {
                const scrollbarWidth = mirror.offsetWidth - mirror.clientWidth;
                const width = `${wrap.scrollWidth - scrollbarWidth}px`;
                if (inner.style.width !== width) inner.style.width = width;
            }
        }

        const activeMirrors = new Set();
        for (const entry of mirrors.values()) activeMirrors.add(entry.mirror);
        for (const mirror of document.querySelectorAll('.table-hscroll')) {
            if (!activeMirrors.has(mirror)) mirror.remove();
        }
    }

    function scheduleUpdate() {
        if (timer !== null) return;
        timer = window.setTimeout(syncMirrors, 80);
    }

    window.addEventListener('resize', scheduleUpdate);
    window.visualViewport?.addEventListener('resize', scheduleUpdate);
    document.addEventListener('DOMContentLoaded', scheduleUpdate);
    new MutationObserver(scheduleUpdate).observe(document.documentElement, { childList: true, subtree: true });
    scheduleUpdate();
})();
