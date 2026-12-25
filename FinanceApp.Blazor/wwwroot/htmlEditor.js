const editors = new WeakMap();

const ALLOWED_TAGS = new Set([
    'p', 'br', 'div', 'span', 'strong', 'b', 'em', 'i', 'u', 's', 'strike', 'del', 'ins',
    'sub', 'sup', 'small', 'mark', 'h1', 'h2', 'h3', 'h4', 'h5', 'h6',
    'ul', 'ol', 'li', 'dl', 'dt', 'dd', 'blockquote', 'pre', 'code', 'hr',
    'a', 'table', 'thead', 'tbody', 'tfoot', 'tr', 'th', 'td', 'caption', 'colgroup', 'col'
]);

const DROP_TAGS = new Set([
    'script', 'style', 'iframe', 'object', 'embed', 'noscript', 'template', 'svg', 'math',
    'form', 'input', 'button', 'select', 'option', 'optgroup', 'textarea', 'link', 'meta',
    'base', 'title', 'head', 'audio', 'video', 'source', 'track', 'canvas', 'dialog',
    'frame', 'frameset', 'applet', 'param', 'portal'
]);

const TABLE_WRAPPER_CLASS = 'stock-comment-table-wrap';
const MAX_DEPTH = 100;
const MAX_TABLE_SPAN = 1000;

function stripControlChars(value) {
    let result = '';
    for (const char of value) {
        if (char.charCodeAt(0) >= 32) {
            result += char;
        }
    }
    return result;
}

function sanitizeHref(value) {
    if (!value) {
        return null;
    }
    const candidate = stripControlChars(value).trim();
    if (!candidate || candidate.length > 2048) {
        return null;
    }
    if (!/^https?:\/\//i.test(candidate) && !/^mailto:/i.test(candidate)) {
        return null;
    }
    return candidate;
}

function copyAllowedAttributes(source, target, tagName) {
    const title = source.getAttribute('title');
    if (title && title.trim()) {
        target.setAttribute('title', title.trim().slice(0, 300));
    }

    if (tagName === 'a') {
        const href = sanitizeHref(source.getAttribute('href'));
        if (href) {
            target.setAttribute('href', href);
            target.setAttribute('target', '_blank');
            target.setAttribute('rel', 'noopener noreferrer');
        }
    } else if (tagName === 'td' || tagName === 'th') {
        for (const attr of ['colspan', 'rowspan']) {
            const raw = source.getAttribute(attr);
            const parsed = raw ? Number.parseInt(raw, 10) : Number.NaN;
            if (Number.isInteger(parsed) && parsed >= 1 && parsed <= MAX_TABLE_SPAN) {
                target.setAttribute(attr, String(parsed));
            }
        }
        const scope = source.getAttribute('scope');
        if (scope === 'row' || scope === 'col' || scope === 'rowgroup' || scope === 'colgroup') {
            target.setAttribute('scope', scope);
        }
    } else if (tagName === 'col' || tagName === 'colgroup') {
        const raw = source.getAttribute('span');
        const parsed = raw ? Number.parseInt(raw, 10) : Number.NaN;
        if (Number.isInteger(parsed) && parsed >= 1 && parsed <= MAX_TABLE_SPAN) {
            target.setAttribute('span', String(parsed));
        }
    } else if (tagName === 'ol') {
        const raw = source.getAttribute('start');
        const parsed = raw ? Number.parseInt(raw, 10) : Number.NaN;
        if (Number.isInteger(parsed)) {
            target.setAttribute('start', String(parsed));
        }
    } else if (tagName === 'div' && source.getAttribute('class') === TABLE_WRAPPER_CLASS) {
        target.setAttribute('class', TABLE_WRAPPER_CLASS);
    }
}

function appendSanitized(parent, node, depth) {
    if (node.nodeType === Node.TEXT_NODE) {
        parent.appendChild(document.createTextNode(node.textContent || ''));
        return;
    }
    if (node.nodeType !== Node.ELEMENT_NODE) {
        return;
    }

    const tagName = (node.localName || node.tagName || '').toLowerCase();
    if (DROP_TAGS.has(tagName)) {
        return;
    }

    if (!ALLOWED_TAGS.has(tagName)) {
        if (depth >= MAX_DEPTH) {
            return;
        }
        for (const child of node.childNodes) {
            appendSanitized(parent, child, depth + 1);
        }
        return;
    }

    if (depth >= MAX_DEPTH) {
        return;
    }

    const clean = document.createElement(tagName);
    copyAllowedAttributes(node, clean, tagName);
    for (const child of node.childNodes) {
        appendSanitized(clean, child, depth + 1);
    }
    parent.appendChild(clean);
}

function sanitizeHtml(html) {
    const template = document.createElement('template');
    template.innerHTML = html || '';
    const container = document.createElement('div');
    for (const child of template.content.childNodes) {
        appendSanitized(container, child, 0);
    }
    for (const table of Array.from(container.querySelectorAll('table'))) {
        if (table.parentElement && table.parentElement.classList.contains(TABLE_WRAPPER_CLASS)) {
            continue;
        }
        const wrapper = document.createElement('div');
        wrapper.className = TABLE_WRAPPER_CLASS;
        table.parentNode?.replaceChild(wrapper, table);
        wrapper.appendChild(table);
    }
    return container.innerHTML;
}

function escapeHtml(value) {
    return (value || '')
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;');
}

function getState(element) {
    let state = editors.get(element);
    if (!state) {
        state = { timer: null, dotNetRef: null, controller: null };
        editors.set(element, state);
    }
    return state;
}

function notifyNow(element) {
    const state = getState(element);
    if (state.timer !== null) {
        window.clearTimeout(state.timer);
        state.timer = null;
    }
    if (state.dotNetRef) {
        state.dotNetRef.invokeMethodAsync('OnEditorInput', element.innerHTML).catch(() => { });
    }
}

function scheduleNotify(element) {
    const state = getState(element);
    if (state.timer !== null) {
        window.clearTimeout(state.timer);
    }
    state.timer = window.setTimeout(() => {
        state.timer = null;
        if (state.dotNetRef) {
            state.dotNetRef.invokeMethodAsync('OnEditorInput', element.innerHTML).catch(() => { });
        }
    }, 250);
}

function bindEvents(element) {
    const state = getState(element);
    if (state.controller) {
        return;
    }
    const controller = new AbortController();
    state.controller = controller;
    const options = { signal: controller.signal };

    element.addEventListener('input', () => scheduleNotify(element), options);
    element.addEventListener('blur', () => notifyNow(element), options);
    element.addEventListener('keydown', (event) => {
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'k') {
            event.preventDefault();
            createLink(element);
        }
    }, options);
    element.addEventListener('paste', (event) => {
        const clipboard = event.clipboardData;
        if (!clipboard) {
            return;
        }
        event.preventDefault();
        const html = clipboard.getData('text/html');
        const text = clipboard.getData('text/plain');
        if (html && html.trim()) {
            const clean = sanitizeHtml(html);
            if (clean) {
                document.execCommand('insertHTML', false, clean);
                notifyNow(element);
                return;
            }
        }
        if (text) {
            const safeText = escapeHtml(text).replace(/\r\n|\r|\n/g, '<br>');
            document.execCommand('insertHTML', false, safeText);
            notifyNow(element);
        }
    }, options);
}

export function init(element, initialHtml, dotNetRef) {
    if (!element) {
        return;
    }
    const state = getState(element);
    state.dotNetRef = dotNetRef;
    bindEvents(element);
    element.innerHTML = initialHtml || '';
}

export function setHtml(element, html) {
    if (!element) {
        return;
    }
    const state = getState(element);
    if (state.timer !== null) {
        window.clearTimeout(state.timer);
        state.timer = null;
    }
    const next = html || '';
    if (element.innerHTML !== next) {
        element.innerHTML = next;
    }
}

export function getHtml(element) {
    return element ? element.innerHTML : '';
}

export function dispose(element) {
    if (!element) {
        return;
    }
    const state = editors.get(element);
    if (state) {
        if (state.timer !== null) {
            window.clearTimeout(state.timer);
            state.timer = null;
        }
        state.controller?.abort();
        state.dotNetRef = null;
        editors.delete(element);
    }
}

export function format(element, command, value) {
    if (!element) {
        return;
    }
    element.focus();
    document.execCommand(command, false, value ?? null);
    notifyNow(element);
}

export function createLink(element) {
    if (!element) {
        return;
    }
    element.focus();
    const selection = window.getSelection();
    const savedRange = selection && selection.rangeCount > 0 ? selection.getRangeAt(0).cloneRange() : null;
    const input = window.prompt('Введите URL ссылки (https://... или mailto:...)', 'https://');
    if (!input) {
        return;
    }
    const href = sanitizeHref(input);
    if (!href) {
        return;
    }
    if (savedRange) {
        selection.removeAllRanges();
        selection.addRange(savedRange);
    }
    document.execCommand('createLink', false, href);
    for (const anchor of element.querySelectorAll('a[href]')) {
        const safe = sanitizeHref(anchor.getAttribute('href'));
        if (!safe) {
            anchor.removeAttribute('href');
            anchor.removeAttribute('target');
            anchor.removeAttribute('rel');
            continue;
        }
        anchor.setAttribute('href', safe);
        anchor.setAttribute('target', '_blank');
        anchor.setAttribute('rel', 'noopener noreferrer');
    }
    notifyNow(element);
}
