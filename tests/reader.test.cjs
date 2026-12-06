const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

// Exercise reader state and save ordering without a browser or a database.
function setup(fetch = async () => ({ ok: true, json: async () => ({ success: true }) })) {
    const elements = new Map();
    function element(id) {
        if (!elements.has(id)) elements.set(id, {
            value: '', textContent: '', hidden: false, disabled: false, style: {},
            dataset: {}, attributes: {}, listeners: {},
            classList: { toggle() {}, contains() { return false; } },
            setAttribute(key, value) { this.attributes[key] = String(value); },
            addEventListener(key, callback) { this.listeners[key] = callback; },
            querySelector() { return { value: 'antiforgery' }; }, focus() {}
        });
        return elements.get(id);
    }
    element('reader').dataset = { bookId: '42', saveUrl: '/Books/SaveProgress' };
    const documentListeners = {};
    const context = vm.createContext({
        console, fetch, setTimeout: () => 1, clearTimeout() {},
        document: {
            getElementById: element, querySelectorAll: () => [],
            querySelector: selector => selector === '.progress-track' ? element('progress') : null,
            createElement: tag => ({ tagName: tag, className: '', textContent: '' }),
            createDocumentFragment: () => ({ children: [], append(...nodes) { this.children.push(...nodes); } }),
            body: element('body'), fullscreenEnabled: false,
            addEventListener: (key, callback) => { documentListeners[key] = callback; }
        },
        window: { addEventListener() {} }
    });
    const source = fs.readFileSync(path.join(__dirname, '../QuanLyThuVien/wwwroot/js/reader.js'), 'utf8');
    vm.runInContext(source.slice(0, source.indexOf('async function initialize()')), context);
    vm.runInContext('ready = true; pdfDocument = { numPages: 252, getPage: async () => ({ getTextContent: async () => ({ items: [] }) }) }; viewer = {currentPageNumber: 1};', context);
    return { run: code => vm.runInContext(code, context), element, documentListeners };
}

test('page navigation rejects fractions and pages outside the document', () => {
    const app = setup();
    app.run('updatePage(12); goToPage(25)');
    assert.equal(app.run('viewer.currentPageNumber'), 25);
    for (const page of [0, -1, 253, 2.5, 'abc']) {
        app.run(`goToPage(${JSON.stringify(page)})`);
        assert.equal(app.run('viewer.currentPageNumber'), 25);
        assert.equal(app.element('pageInput').value, 12);
    }
});

test('page controls and progress reflect the current page', () => {
    const app = setup();
    app.run('updatePage(1)');
    assert.equal(app.element('previousPage').disabled, true);
    assert.equal(app.element('nextPage').disabled, false);
    app.run('updatePage(252)');
    assert.equal(app.element('nextPage').disabled, true);
    assert.equal(app.element('progressFill').style.width, '100%');
    assert.equal(app.element('progress').attributes['aria-valuenow'], '100');
});

test('save requests stay sequential and coalesce to the most recent page', async () => {
    const requests = [];
    let release;
    const app = setup(async (url, options) => {
        requests.push({ url, ...options });
        if (requests.length === 1) await new Promise(resolve => { release = resolve; });
        return { ok: true, json: async () => ({ success: true }) };
    });
    const first = app.run('updatePage(10); saveProgress()');
    await app.run('updatePage(11); saveProgress()');
    await app.run('updatePage(12); saveProgress()');
    assert.equal(requests.length, 1);
    release();
    await first;
    assert.deepEqual(requests.map(request => JSON.parse(request.body).page), [10, 12]);
    assert.equal(requests[0].headers.RequestVerificationToken, 'antiforgery');
    assert.equal(requests[0].keepalive, true);
    assert.equal(JSON.parse(requests[0].body).bookId, 42);
    assert.equal(app.element('saveStatus').textContent, 'Đã lưu trang 12');
    await app.run('saveProgress()');
    assert.equal(requests.length, 2);
});

test('a failed save reports failure and can be retried', async () => {
    let calls = 0;
    const app = setup(async () => ({ ok: ++calls > 1, json: async () => ({ success: true }) }));
    await app.run('updatePage(20); saveProgress()');
    assert.equal(app.element('saveStatus').dataset.state, 'error');
    assert.equal(app.element('saveButton').textContent, 'Thử lưu lại');
    assert.equal(app.run('lastSavedPage'), null);
    await app.run('saveProgress(true)');
    assert.equal(app.run('lastSavedPage'), 20);
    assert.equal(app.element('saveStatus').textContent, 'Đã lưu trang 20');
});

test('search forwards next/previous requests with highlighting', () => {
    const app = setup();
    app.run('globalThis.captured = []; eventBus = { dispatch(name, data) { globalThis.captured.push({name, data}); } }');
    app.element('searchInput').value = 'thư viện';
    app.run('find(true, true)');
    // Read back plain JSON to avoid realm differences.
    const events = JSON.parse(app.run('JSON.stringify(globalThis.captured)'));
    assert.equal(events[0].name, 'find');
    assert.equal(events[0].data.query, 'thư viện');
    assert.equal(events[0].data.type, 'again');
    assert.equal(events[0].data.findPrevious, true);
    assert.equal(events[0].data.highlightAll, true);
});

test('no progress is saved before the document is ready', async () => {
    let requests = 0;
    const app = setup(async () => { requests++; });
    await app.run('ready = false; saveProgress(true)');
    assert.equal(requests, 0);
});

test('window.readerGoToPage and reader:jumpto event navigate cleanly', () => {
    const app = setup();
    app.run('window.readerGoToPage(37)');
    assert.equal(app.run('viewer.currentPageNumber'), 37);
    assert.equal(app.run('typeof window.readerGoToPage'), 'function');
});

test('saveProgress sends isExplicit boolean in payload', async () => {
    const requests = [];
    const app = setup(async (url, options) => {
        requests.push(JSON.parse(options.body));
        return { ok: true, json: async () => ({ success: true }) };
    });
    await app.run('updatePage(15); saveProgress(false)');
    assert.equal(requests[0].isExplicit, false);
    await app.run('updatePage(16); saveProgress(true)');
    assert.equal(requests[1].isExplicit, true);
});

test('groupTextItemsToBlocks merges wrapped lines into readable mobile paragraphs and detects headings', () => {
    const app = setup();
    const blocks = JSON.parse(app.run(`JSON.stringify(groupTextItemsToBlocks([
        { str: 'Chapter 1: Architecture', transform: [20, 0, 0, 20, 40, 700], width: 180 },
        { str: 'Modern containerized apps', transform: [12, 0, 0, 12, 40, 660], width: 140 },
        { str: 'scale reliably in', transform: [12, 0, 0, 12, 40, 646], width: 100 },
        { str: 'production.', transform: [12, 0, 0, 12, 40, 632], width: 60 },
        { str: 'Second paragraph starts here.', transform: [12, 0, 0, 12, 40, 590], width: 160 }
    ]))`));

    assert.equal(blocks.length, 3);
    assert.equal(blocks[0].isHeading, true);
    assert.equal(blocks[0].text, 'Chapter 1: Architecture');
    assert.equal(blocks[1].isHeading, false);
    assert.equal(blocks[1].text, 'Modern containerized apps scale reliably in production.');
    assert.equal(blocks[2].text, 'Second paragraph starts here.');
});

test('reflow mode navigates without hidden viewer scroll and syncs PDF viewer on exit', async () => {
    const app = setup();
    app.element('reflowContent').append = () => {};
    app.run('updatePage(2); setReflowMode(true);');
    assert.equal(app.element('viewerContainer').hidden, true);
    assert.equal(app.element('reflowContainer').hidden, false);

    app.run('goToPage(5);');
    await new Promise(resolve => setTimeout(resolve, 0));
    assert.equal(app.run('currentPage'), 5);
    assert.equal(app.element('pageInput').value, 5);
    // Do not force PDF.js viewer scroll while hidden container has no offsetParent.
    assert.equal(app.run('viewer.currentPageNumber'), 1);

    app.run('setReflowMode(false);');
    assert.equal(app.element('viewerContainer').hidden, false);
    assert.equal(app.element('reflowContainer').hidden, true);
    assert.equal(app.run('viewer.currentPageNumber'), 5);
});

test('read-only books block save/print shortcuts and context menu while keeping search active', () => {
    const elements = new Map();
    function element(id) {
        if (!elements.has(id)) elements.set(id, {
            value: '', textContent: '', hidden: false, disabled: false, style: {},
            dataset: {}, attributes: {}, listeners: {},
            classList: { toggle() {}, contains() { return false; } },
            setAttribute(key, value) { this.attributes[key] = String(value); },
            addEventListener(key, callback) { this.listeners[key] = callback; },
            querySelector() { return { value: 'antiforgery' }; }, focus() {}
        });
        return elements.get(id);
    }
    element('reader').dataset = { bookId: '6', saveUrl: '/Books/SaveProgress', allowDownload: 'false' };
    const documentListeners = {};
    const context = vm.createContext({
        console, fetch: async () => ({ ok: true, json: async () => ({ success: true }) }),
        setTimeout: () => 1, clearTimeout() {},
        document: {
            getElementById: element, querySelectorAll: () => [],
            querySelector: selector => selector === '.progress-track' ? element('progress') : null,
            createElement: tag => ({ tagName: tag, className: '', textContent: '' }),
            createDocumentFragment: () => ({ children: [], append(...nodes) { this.children.push(...nodes); } }),
            body: element('body'), fullscreenEnabled: false,
            addEventListener: (key, callback) => { documentListeners[key] = callback; }
        },
        window: { addEventListener() {} }
    });
    const source = fs.readFileSync(path.join(__dirname, '../QuanLyThuVien/wwwroot/js/reader.js'), 'utf8');
    vm.runInContext(source.slice(0, source.indexOf('async function initialize()')), context);
    vm.runInContext('ready = true;', context);

    const makeKeyEvent = key => {
        let prevented = false;
        return {
            key, ctrlKey: true, metaKey: false, altKey: false,
            target: { closest: () => null },
            preventDefault() { prevented = true; },
            get prevented() { return prevented; }
        };
    };

    const saveEv = makeKeyEvent('s');
    const printEv = makeKeyEvent('p');
    const findEv = makeKeyEvent('f');
    documentListeners.keydown(saveEv);
    documentListeners.keydown(printEv);
    documentListeners.keydown(findEv);
    assert.equal(saveEv.prevented, true);
    assert.equal(printEv.prevented, true);
    assert.equal(findEv.prevented, true); // Ctrl+F handled by reader search

    let ctxPrevented = false;
    elements.get('viewerContainer').listeners.contextmenu({ preventDefault() { ctxPrevented = true; } });
    assert.equal(ctxPrevented, true);
});
