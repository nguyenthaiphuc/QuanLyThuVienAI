const { test } = require('node:test');
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

function setupChatbot(options = {}) {
    const elements = new Map();
    const documentListeners = {};
    const windowListeners = {};
    const sessionData = new Map(Object.entries(options.session || {}));
    const localData = new Map(Object.entries(options.local || {}));
    const bodyClasses = new Set(options.bodyClasses || []);
    const rootStyleProps = new Map();
    const dispatchedEvents = [];
    const fetchRequests = [];
    let stoppedTracksCount = 0;

    function makeElement(id) {
        const classSet = new Set();
        const attrs = {};
        const el = {
            id,
            value: '',
            textContent: '',
            innerHTML: '',
            hidden: false,
            disabled: false,
            checked: false,
            scrollTop: 0,
            get scrollHeight() {
                return id === 'chat-input' ? ((this.value || '').length > 25 ? 84 : 36) : 200;
            },
            scrollLeft: 0,
            scrollWidth: 120,
            style: {},
            attributes: attrs,
            listeners: {},
            children: [],
            classList: {
                add(...names) { names.forEach(n => classSet.add(n)); },
                remove(...names) { names.forEach(n => classSet.delete(n)); },
                toggle(name, force) {
                    if (force === undefined) {
                        if (classSet.has(name)) classSet.delete(name);
                        else classSet.add(name);
                        return classSet.has(name);
                    }
                    if (force) classSet.add(name);
                    else classSet.delete(name);
                    return force;
                },
                contains(name) { return classSet.has(name); }
            },
            setAttribute(k, v) { attrs[k] = String(v); },
            getAttribute(k) { return attrs[k] ?? null; },
            addEventListener(type, cb) {
                this.listeners[type] = this.listeners[type] || [];
                this.listeners[type].push(cb);
            },
            dispatch(type, event = {}) {
                for (const cb of this.listeners[type] || []) {
                    cb({ preventDefault() {}, target: this, ...event });
                }
            },
            appendChild(child) { this.children.push(child); return child; },
            insertBefore(node) { this.children.push(node); return node; },
            querySelectorAll() { return []; },
            setPointerCapture() {},
            releasePointerCapture() {},
            focus() {}
        };
        return el;
    }

    function getEl(id) {
        if (!elements.has(id)) elements.set(id, makeElement(id));
        return elements.get(id);
    }

    const recorderInstances = [];
    let FakeMediaRecorder = null;
    if (options.recorderSupported !== false) {
        FakeMediaRecorder = class {
            static isTypeSupported(mime) {
                return options.supportedMime ? mime === options.supportedMime : mime === 'audio/webm;codecs=opus';
            }
            constructor(stream, opts = {}) {
                this.stream = stream;
                this.mimeType = opts.mimeType || 'audio/webm;codecs=opus';
                this.state = 'inactive';
                recorderInstances.push(this);
            }
            start() {
                this.state = 'recording';
                if (!options.emptyChunks) {
                    this.ondataavailable?.({ data: { size: options.chunkSize || 2048, type: this.mimeType } });
                }
            }
            stop() {
                this.state = 'inactive';
                this.onstop?.();
            }
        };
    }

    class FakeBlob {
        constructor(parts, opts = {}) {
            this.parts = parts;
            this.type = opts.type || '';
            this.size = parts.reduce((acc, p) => acc + (p?.size || 0), 0);
        }
    }

    class FakeFormData {
        constructor() { this.entries = new Map(); }
        append(key, val, filename) { this.entries.set(key, { val, filename }); }
    }

    class FakeAbortController {
        constructor() {
            this.signal = { aborted: false };
            this.aborted = false;
        }
        abort() {
            this.aborted = true;
            this.signal.aborted = true;
        }
    }

    const storageApi = map => ({
        getItem: k => (map.has(k) ? map.get(k) : null),
        setItem: (k, v) => map.set(k, String(v)),
        removeItem: k => map.delete(k)
    });

    const navigatorObj = options.recorderSupported === false
        ? {}
        : {
            mediaDevices: {
                async getUserMedia() {
                    if (options.getUserMediaError) {
                        throw options.getUserMediaError;
                    }
                    return {
                        getTracks() {
                            return [{ stop() { stoppedTracksCount++; } }];
                        }
                    };
                }
            }
        };

    const context = vm.createContext({
        console,
        setTimeout,
        clearTimeout,
        setInterval,
        clearInterval,
        CustomEvent: function (type, init) { return { type, detail: init?.detail }; },
        URL,
        TextDecoder,
        Blob: FakeBlob,
        FormData: FakeFormData,
        AbortController: FakeAbortController,
        navigator: navigatorObj,
        localStorage: storageApi(localData),
        sessionStorage: storageApi(sessionData),
        fetch: options.fetch || (async (url, init) => {
            fetchRequests.push({ url, init });
            if (url.includes('/api/chat/status')) {
                return { ok: true, json: async () => ({ isEnabled: true, isSpeechEnabled: true }) };
            }
            if (url.includes('/api/chat/transcribe')) {
                if (options.transcribeStatus && options.transcribeStatus !== 200) {
                    return {
                        ok: false,
                        status: options.transcribeStatus,
                        json: async () => ({ success: false, message: options.transcribeErrorMessage || 'Lỗi STT' })
                    };
                }
                return {
                    ok: true,
                    status: 200,
                    json: async () => ({ success: true, text: options.transcribeText ?? 'tóm tắt chương 2' })
                };
            }
            return {
                ok: true,
                body: {
                    getReader() {
                        let doneOnce = false;
                        return {
                            async read() {
                                if (doneOnce) return { done: true };
                                doneOnce = true;
                                return {
                                    done: false,
                                    value: new TextEncoder().encode('data: {"text":"OK"}\n\n')
                                };
                            }
                        };
                    }
                }
            };
        }),
        document: {
            hidden: false,
            getElementById: id => getEl(id),
            createElement: tag => makeElement(tag),
            documentElement: {
                style: {
                    setProperty: (k, v) => rootStyleProps.set(k, v),
                    getPropertyValue: k => rootStyleProps.get(k) || '',
                    removeProperty: k => rootStyleProps.delete(k)
                }
            },
            body: {
                classList: {
                    add(...names) { names.forEach(n => bodyClasses.add(n)); },
                    remove(...names) { names.forEach(n => bodyClasses.delete(n)); },
                    toggle(name, force) {
                        if (force) bodyClasses.add(name);
                        else bodyClasses.delete(name);
                        return force;
                    },
                    contains: name => bodyClasses.has(name)
                }
            },
            addEventListener(type, cb) {
                documentListeners[type] = documentListeners[type] || [];
                documentListeners[type].push(cb);
            }
        },
        window: {
            innerWidth: options.innerWidth ?? 1280,
            innerHeight: options.innerHeight ?? 800,
            visualViewport: {
                height: options.viewportHeight ?? (options.innerHeight ?? 800),
                addEventListener() {}
            },
            isSecureContext: options.isSecureContext ?? true,
            currentReadingBookId: options.currentReadingBookId ?? null,
            currentReadingPage: options.currentReadingPage ?? null,
            readerGoToPage: options.readerGoToPage || null,
            history: { replaceState() {} },
            MediaRecorder: FakeMediaRecorder,
            matchMedia: q => ({
                matches: q.includes('991.98') ? (options.innerWidth ?? 1280) <= 991.98 : false
            }),
            addEventListener(type, cb) {
                windowListeners[type] = windowListeners[type] || [];
                windowListeners[type].push(cb);
            },
            dispatchEvent(evt) { dispatchedEvents.push(evt); }
        }
    });
    context.window.window = context.window;
    context.globalThis = context;
    context.MediaRecorder = FakeMediaRecorder;
    context.isSecureContext = context.window.isSecureContext;
    context.localStorage = context.localStorage;
    context.sessionStorage = context.sessionStorage;

    const source = fs.readFileSync(path.join(__dirname, '../QuanLyThuVien/wwwroot/js/chatbot.js'), 'utf8');
    vm.runInContext(source, context);

    return {
        core: context.window.__libraryChatCore,
        el: getEl,
        bodyClasses,
        rootStyleProps,
        dispatchedEvents,
        fetchRequests,
        localData,
        sessionData,
        recorderInstances,
        getStoppedTracks: () => stoppedTracksCount,
        triggerDocumentClick(target) {
            for (const cb of documentListeners.click || []) {
                cb({ preventDefault() {}, target });
            }
        }
    };
}

test('formatMarkdown sanitizes malicious javascript links and escapes quotes', () => {
    const app = setupChatbot();
    assert.equal(app.core.formatMarkdown('[Nhấn vào đây](javascript:alert("XSS"))'), 'Nhấn vào đây');
    const escaped = app.core.formatMarkdown('[Bấm](/Books/Details/1" onmouseover="alert(1))');
    assert.ok(escaped.startsWith('<a href="/Books/Details/1&quot;'));
    assert.ok(!escaped.includes('" onmouseover='));
    assert.equal(
        app.core.formatMarkdown('[Mở trang 37](/Books/Read/1?page=37)'),
        '<a href="/Books/Read/1?page=37" target="_blank" rel="noopener noreferrer">Mở trang 37</a>'
    );
});

test('matchReaderJump intercepts link only when reading the same book', () => {
    const app = setupChatbot();
    const plain = obj => JSON.parse(JSON.stringify(obj));
    assert.deepEqual(plain(app.core.matchReaderJump('/Books/Read/42?page=37', 42)), { handled: true, targetBookId: 42, targetPage: 37 });
    assert.deepEqual(plain(app.core.matchReaderJump('/Books/Read/99?page=37', 42)), { handled: false });
    assert.deepEqual(plain(app.core.matchReaderJump('/Books/Details/42', 42)), { handled: false });
});

test('split-pane size calculators clamp desktop width and mobile reader/keyboard heights cleanly', () => {
    const app = setupChatbot();
    assert.equal(app.core.clampDesktopWidth(180, 1440), 300);
    assert.equal(app.core.clampDesktopWidth(900, 1440), 720);
    assert.equal(app.core.clampDesktopWidth(460, 1440), 460);

    const reader740 = app.core.computeMobilePaneHeight(740, 44, true);
    assert.equal(reader740, 326);
    assert.ok(740 - reader740 >= 400);

    const reader420Max = app.core.computeMobilePaneHeight(420, 90, true);
    assert.equal(reader420Max, 295);
    assert.ok(420 - reader420Max >= 125);
});

test('mobile Reader split-pane stays open when jumping pages via in-chat link', () => {
    let jumpedTo = null;
    const app = setupChatbot({
        innerWidth: 360,
        innerHeight: 740,
        bodyClasses: ['reader-page'],
        currentReadingBookId: 1,
        readerGoToPage(page) { jumpedTo = page; }
    });

    app.triggerDocumentClick({
        closest: sel => sel === '[data-toggle-chat]' ? app.el('readerChatToggle') : null
    });
    assert.equal(app.el('chat-panel').style.display, 'flex');
    assert.equal(app.bodyClasses.has('reader-chat-open'), true);
    assert.equal(app.rootStyleProps.get('--reader-chat-height'), '326px');

    app.el('chat-messages').dispatch('click', {
        target: {
            closest: sel => sel === 'a' ? { getAttribute: () => '/Books/Read/1?page=18' } : null
        }
    });
    assert.equal(jumpedTo, 18);
    assert.equal(app.bodyClasses.has('reader-chat-open'), true);
    assert.equal(app.el('chat-panel').style.display, 'flex');

    app.triggerDocumentClick({
        closest: sel => sel === '[data-toggle-chat]' ? app.el('readerChatToggle') : null
    });
    assert.equal(app.bodyClasses.has('reader-chat-open'), false);
    assert.equal(app.el('chat-panel').style.display, 'none');
});

test('Gemini STT puts transcript into textarea for user review and editing before StreamChat send', async () => {
    const app = setupChatbot({
        innerWidth: 360,
        innerHeight: 740,
        currentReadingBookId: 10,
        supportedMime: 'audio/mp4',
        transcribeText: 'giải thích phần DDD'
    });
    assert.equal(app.el('btn-chat-voice').hidden, false);
    assert.equal(app.core.getAudioFileName('audio/mp4'), 'recording.m4a');
    assert.equal(app.core.formatRecordingDuration(65), '01:05');

    // Keep existing draft before pressing Mic
    app.el('chat-input').value = 'Xin chào,';
    app.el('btn-chat-voice').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 10));

    assert.equal(app.recorderInstances.length, 1);
    assert.equal(app.el('btn-chat-voice').classList.contains('listening'), true);

    // Stop via "Xong" -> uploads audio/m4a + bookId=10 to /api/chat/transcribe
    app.el('btn-voice-stop').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 20));

    assert.equal(app.getStoppedTracks(), 1);
    const transcribeCall = app.fetchRequests.find(r => r.url === '/api/chat/transcribe');
    assert.ok(transcribeCall);
    assert.equal(transcribeCall.init.body.entries.get('bookId').val, '10');
    assert.equal(transcribeCall.init.body.entries.get('mimeType').val, 'audio/mp4');

    // Transcript inserted into textarea WITHOUT auto-sending to /api/chat/stream
    assert.equal(app.el('chat-input').value, 'Xin chào, giải thích phần DDD');
    assert.equal(app.fetchRequests.some(r => r.url === '/api/chat/stream'), false);

    // User edits transcript and submits manually
    app.el('chat-input').value = 'Xin chào, giải thích phần DDD và CQRS';
    app.el('btn-chat-send').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 15));

    const streamCall = app.fetchRequests.find(r => r.url === '/api/chat/stream');
    assert.ok(streamCall);
    const body = JSON.parse(streamCall.init.body);
    assert.equal(body.messages.at(-1).text, 'Xin chào, giải thích phần DDD và CQRS');
    assert.equal(app.el('chat-input').value, '');
    assert.equal(app.el('chat-input').style.height, '36px');
});

test('Gemini STT handles unsupported browser, insecure context, permission denial, cancel, and 429 cleanly', async () => {
    const unsupported = setupChatbot({ recorderSupported: false });
    assert.equal(unsupported.el('btn-chat-voice').hidden, true);

    const insecure = setupChatbot({ isSecureContext: false });
    insecure.el('btn-chat-voice').dispatch('click');
    assert.equal(insecure.el('chat-voice-bar').hidden, false);
    assert.equal(insecure.el('chat-voice-bar').classList.contains('is-error'), true);
    assert.ok(insecure.el('chat-voice-status').textContent.includes('HTTPS'));
    insecure.el('btn-voice-cancel').dispatch('click');

    const denied = setupChatbot({ getUserMediaError: { name: 'NotAllowedError' } });
    denied.el('btn-chat-voice').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 10));
    assert.ok(denied.el('chat-voice-status').textContent.includes('Micro'));
    denied.el('btn-voice-cancel').dispatch('click');

    // Cancelling during active recording stops tracks cleanly without calling /api/chat/transcribe
    const cancelApp = setupChatbot({});
    cancelApp.el('chat-input').value = 'Ghi chú giữ nguyên';
    cancelApp.el('btn-chat-voice').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 10));
    cancelApp.el('btn-voice-cancel').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 10));
    assert.equal(cancelApp.getStoppedTracks(), 1);
    assert.equal(cancelApp.fetchRequests.length, 0);
    assert.equal(cancelApp.el('chat-input').value, 'Ghi chú giữ nguyên');

    // Server 429 rate-limit message surfaces cleanly in error banner
    const rateLimited = setupChatbot({ transcribeStatus: 429, transcribeErrorMessage: 'Quá giới hạn Free Tier' });
    rateLimited.el('btn-chat-voice').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 10));
    rateLimited.el('btn-voice-stop').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 20));
    assert.equal(rateLimited.el('chat-voice-bar').classList.contains('is-error'), true);
    assert.equal(rateLimited.el('chat-voice-status').textContent, 'Quá giới hạn Free Tier');

    // Cancelling while /api/chat/transcribe upload is in flight aborts fetch and restores clean UI state
    let resolvePendingFetch = null;
    let capturedAbortSignal = null;
    const inflightApp = setupChatbot({
        fetch: (url, init) => {
            capturedAbortSignal = init?.signal;
            return new Promise(resolve => { resolvePendingFetch = resolve; });
        }
    });
    inflightApp.el('chat-input').value = 'Nháp đang gõ';
    inflightApp.el('btn-chat-voice').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 10));
    inflightApp.el('btn-voice-stop').dispatch('click');
    await new Promise(resolve => setTimeout(resolve, 5));
    assert.equal(inflightApp.el('chat-voice-bar').hidden, false);
    assert.equal(capturedAbortSignal.aborted, false);

    inflightApp.el('btn-voice-cancel').dispatch('click');
    assert.equal(capturedAbortSignal.aborted, true);
    assert.equal(inflightApp.el('chat-voice-bar').hidden, true);
    assert.equal(inflightApp.el('btn-chat-voice').disabled, false);
    assert.equal(inflightApp.el('btn-chat-send').disabled, false);
    assert.equal(inflightApp.el('chat-input').value, 'Nháp đang gõ');
    resolvePendingFetch?.({ ok: false, status: 499, json: async () => ({}) });
});
