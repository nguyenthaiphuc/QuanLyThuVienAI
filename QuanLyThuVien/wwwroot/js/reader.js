const $ = id => document.getElementById(id);
const root = $('reader');
const container = $('viewerContainer');
const controls = [...document.querySelectorAll('[data-document-control]')];
const token = root.querySelector('input[name="__RequestVerificationToken"]').value;
const allowDownload = root.dataset.allowDownload !== 'false';
let viewer, eventBus, pdfDocument;
let ready = false;
let currentPage = 1;
let saveTimer, searchTimer;
let pendingPage = null;
let saving = false;
let lastSavedPage = null;
let thumbnailsBuilt = false;
let reflowMode = false;
let reflowFontSize = 17;

function groupTextItemsToBlocks(items) {
    if (!Array.isArray(items) || items.length === 0) return [];
    const lines = [];
    for (const item of items) {
        const str = (item?.str ?? '').replace(/\s+/g, ' ');
        if (!str.trim()) continue;
        const tr = item.transform || [12, 0, 0, 12, 0, 0];
        const fontSize = Math.hypot(tr[0], tr[1]) || Math.abs(tr[3]) || 12;
        const x = tr[4] || 0;
        const y = tr[5] || 0;
        const last = lines[lines.length - 1];
        if (last && Math.abs(last.y - y) <= Math.max(3, fontSize * 0.45)) {
            const gap = x - (last.lastX || x);
            const needsSpace = gap > fontSize * 0.18 && !last.text.endsWith(' ') && !str.startsWith(' ');
            last.text += (needsSpace ? ' ' : '') + str.trim();
            last.lastX = x + (item.width || 0);
            last.fontSize = Math.max(last.fontSize, fontSize);
        } else {
            lines.push({ y, lastX: x + (item.width || 0), fontSize, text: str.trim() });
        }
    }
    if (lines.length === 0) return [];
    const sizes = lines.map(l => l.fontSize).sort((a, b) => a - b);
    const medianSize = sizes[Math.floor(sizes.length / 2)] || 12;
    const blocks = [];
    let current = null;
    for (let i = 0; i < lines.length; i++) {
        const line = lines[i];
        const prev = i > 0 ? lines[i - 1] : null;
        const isHeading = line.fontSize >= medianSize * 1.24 && line.text.length <= 120;
        const bigYGap = prev ? Math.abs(prev.y - line.y) > line.fontSize * 1.65 : true;
        if (!current || isHeading || current.isHeading || bigYGap) {
            current = { isHeading, text: line.text };
            blocks.push(current);
        } else {
            current.text = current.text.endsWith('\u00AD')
                ? current.text.slice(0, -1) + line.text
                : current.text.endsWith('-')
                    ? current.text + line.text
                    : `${current.text} ${line.text}`;
        }
    }
    return blocks;
}

async function renderReflowPage(pageNumber) {
    if (!reflowMode || !pdfDocument) return;
    const content = $('reflowContent');
    const badge = $('reflowPageBadge');
    if (badge) badge.textContent = `Chế độ đọc chữ • Trang ${pageNumber} / ${pdfDocument.numPages}`;
    if (!content) return;
    content.textContent = '';
    try {
        const page = await pdfDocument.getPage(pageNumber);
        const tc = await page.getTextContent();
        const blocks = groupTextItemsToBlocks(tc.items);
        if (blocks.length === 0) {
            const box = document.createElement('div');
            box.className = 'reflow-empty';
            box.textContent = 'Trang này là ảnh scan chưa có lớp văn bản trích xuất được. Hãy nhấn "Xem bản PDF" để đọc trực tiếp trang ảnh.';
            content.append(box);
        } else {
            const frag = document.createDocumentFragment();
            for (const block of blocks) {
                const el = document.createElement(block.isHeading ? 'h2' : 'p');
                el.textContent = block.text;
                frag.append(el);
            }
            content.append(frag);
        }
        const containerEl = $('reflowContainer');
        if (containerEl) containerEl.scrollTop = 0;
    } catch {
        const errBox = document.createElement('div');
        errBox.className = 'reflow-empty';
        errBox.textContent = 'Không thể trích xuất văn bản của trang này. Vui lòng chuyển sang "Xem bản PDF".';
        content.append(errBox);
    }
}

function setReflowMode(enabled) {
    reflowMode = Boolean(enabled);
    const vc = $('viewerContainer');
    const rc = $('reflowContainer');
    const btn = $('reflowToggle');
    if (vc) vc.hidden = reflowMode;
    if (rc) rc.hidden = !reflowMode;
    if (btn) {
        btn.setAttribute('aria-pressed', String(reflowMode));
        btn.setAttribute('aria-label', reflowMode ? 'Quay lại bản PDF gốc' : 'Bật chế độ đọc văn bản');
    }
    if (reflowMode && ready) {
        void renderReflowPage(currentPage);
    } else if (!reflowMode && ready && viewer) {
        const targetPage = currentPage;
        const preset = $('zoomSelect')?.value;
        if (preset === 'page-width' || preset === 'page-fit') {
            viewer.currentScaleValue = preset;
        }
        if (viewer.currentPageNumber !== targetPage) {
            viewer.currentPageNumber = targetPage;
        }
    }
}

function adjustReflowFont(delta) {
    reflowFontSize = Math.min(24, Math.max(14, reflowFontSize + delta));
    document.documentElement?.style?.setProperty?.('--reflow-size', `${reflowFontSize}px`);
}

function status(message, error = false) {
    $('saveStatus').textContent = message;
    $('saveStatus').dataset.state = error ? 'error' : 'ok';
    // Keep save failures visible on narrow screens too.
    $('saveButton').title = message;
    $('saveButton').textContent = error ? 'Thử lưu lại' : 'Lưu trang';
}

// Serialize requests so an older response cannot overwrite the latest page.
async function saveProgress(force = false) {
    clearTimeout(saveTimer);
    if (!ready) return;
    if (!force && currentPage === lastSavedPage && !saving) return;
    pendingPage = currentPage;
    if (saving) return;
    saving = true;
    while (pendingPage !== null) {
        const page = pendingPage;
        pendingPage = null;
        status('Đang lưu…');
        try {
            const response = await fetch(root.dataset.saveUrl, {
                method: 'POST',
                credentials: 'same-origin',
                headers: { 'Content-Type': 'application/json', 'RequestVerificationToken': token },
                body: JSON.stringify({ bookId: Number(root.dataset.bookId), page, isExplicit: force }),
                keepalive: true
            });
            if (!response.ok || !(await response.json()).success) throw new Error('Save failed');
            lastSavedPage = page;
            if (page === currentPage) status(`Đã lưu trang ${page}`);
        } catch {
            status('Chưa lưu được. Bấm Lưu trang để thử lại.', true);
        }
    }
    saving = false;
}

function updatePage(page) {
    currentPage = page;
    window.currentReadingBookId = Number(root.dataset.bookId);
    window.currentReadingPage = page;

    // Cập nhật query param ?page=X trên URL mà không reload trang
    try {
        const url = new URL(window.location);
        if (url.searchParams.get('page') !== String(page)) {
            url.searchParams.set('page', page);
            window.history.replaceState({}, '', url);
        }
    } catch (e) {}

    $('pageInput').value = page;
    $('previousPage').disabled = page <= 1;
    $('nextPage').disabled = page >= pdfDocument.numPages;
    const progress = Math.round(page / pdfDocument.numPages * 100);
    $('progressFill').style.width = `${progress}%`;
    document.querySelector('.progress-track').setAttribute('aria-valuenow', progress);
    document.querySelector('.progress-track').setAttribute('aria-valuetext', `Trang ${page} trên ${pdfDocument.numPages}`);
    document.querySelector('.thumbnail[aria-current]')?.removeAttribute('aria-current');
    $(`thumbnail-${page}`)?.setAttribute('aria-current', 'page');
    if (reflowMode) void renderReflowPage(page);
    clearTimeout(saveTimer);
    saveTimer = setTimeout(() => saveProgress(), 700);
}

function goToPage(page) {
    if (!ready) return;
    const value = Number(page);
    if (!Number.isInteger(value) || value < 1 || value > pdfDocument.numPages) {
        $('pageInput').value = currentPage;
        return;
    }
    if (reflowMode) {
        updatePage(value);
        return;
    }
    viewer.currentPageNumber = value;
}
window.readerGoToPage = goToPage;
window.addEventListener('reader:jumpto', event => {
    if (event.detail && event.detail.page) {
        goToPage(event.detail.page);
    }
});
window.addEventListener('reader:layoutchange', () => {
    if (!ready || !viewer) return;
    const preset = $('zoomSelect')?.value;
    requestAnimationFrame(() => {
        if (!ready || !viewer) return;
        if (preset === 'page-width' || preset === 'page-fit') {
            viewer.currentScaleValue = preset;
        } else {
            viewer.update?.();
        }
    });
});

function setSearch(open) {
    $('searchPanel').hidden = !open;
    $('searchToggle').setAttribute('aria-expanded', open);
    if (open) $('searchInput').focus();
    else {
        clearTimeout(searchTimer);
        eventBus?.dispatch('findbarclose', { source: root });
        $('searchToggle').focus();
    }
}

function find(again = false, previous = false) {
    if (!ready) return;
    clearTimeout(searchTimer);
    eventBus.dispatch('find', {
        source: root, type: again ? 'again' : '', query: $('searchInput').value,
        phraseSearch: true, caseSensitive: false, entireWord: false,
        highlightAll: true, findPrevious: previous, matchDiacritics: false
    });
}

function updateMatches({ current, total }) {
    $('searchStatus').textContent = total ? `${current} / ${total} kết quả` : '';
}

async function buildThumbnails() {
    if (thumbnailsBuilt) return;
    thumbnailsBuilt = true;
    const list = $('thumbnailList');
    // Thumbnails render only as they enter the sidebar viewport, one at a time.
    let renderQueue = Promise.resolve();
    const observer = new IntersectionObserver(entries => {
        for (const entry of entries) {
            if (!entry.isIntersecting) continue;
            observer.unobserve(entry.target);
            renderQueue = renderQueue.then(async () => {
                const page = await pdfDocument.getPage(Number(entry.target.dataset.page));
                const viewport = page.getViewport({ scale: 220 / page.getViewport({ scale: 1 }).width });
                const canvas = document.createElement('canvas');
                canvas.width = Math.ceil(viewport.width);
                canvas.height = Math.ceil(viewport.height);
                canvas.setAttribute('aria-hidden', 'true');
                await page.render({ canvasContext: canvas.getContext('2d'), viewport }).promise;
                entry.target.firstElementChild.replaceWith(canvas);
            }).catch(() => { /* The numbered page button remains usable. */ });
        }
    }, { root: list, rootMargin: '150px' });
    const fragment = document.createDocumentFragment();
    for (let page = 1; page <= pdfDocument.numPages; page++) {
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'thumbnail';
        button.id = `thumbnail-${page}`;
        button.dataset.page = page;
        button.setAttribute('aria-label', `Đến trang ${page}`);
        if (page === currentPage) button.setAttribute('aria-current', 'page');
        const placeholder = document.createElement('span');
        placeholder.className = 'thumbnail-placeholder';
        placeholder.textContent = page;
        const label = document.createElement('span');
        label.textContent = `Trang ${page}`;
        button.append(placeholder, label);
        button.addEventListener('click', () => {
            goToPage(page);
            if (matchMedia('(max-width: 640px)').matches) setSidebar(false);
        });
        fragment.append(button);
    }
    list.append(fragment);
    for (const button of list.children) observer.observe(button);
}

function setSidebar(open) {
    $('pageSidebar').hidden = !open;
    $('sidebarToggle').setAttribute('aria-expanded', open);
    if (open) {
        void buildThumbnails();
        $(`thumbnail-${currentPage}`)?.scrollIntoView({ block: 'nearest' });
    } else $('sidebarToggle').focus();
}

$('reflowToggle')?.addEventListener('click', () => setReflowMode(!reflowMode));
$('reflowExitBtn')?.addEventListener('click', () => setReflowMode(false));
$('reflowFontUp')?.addEventListener('click', () => adjustReflowFont(2));
$('reflowFontDown')?.addEventListener('click', () => adjustReflowFont(-2));
$('fullscreenToggle').hidden = !document.fullscreenEnabled;
$('fullscreenToggle').addEventListener('click', async () => {
    try {
        if (document.fullscreenElement) await document.exitFullscreen();
        else await document.documentElement.requestFullscreen();
    } catch { status('Trình duyệt chưa cho phép toàn màn hình.', true); }
});
document.addEventListener('fullscreenchange', () => {
    const active = Boolean(document.fullscreenElement);
    $('fullscreenToggle').setAttribute('aria-pressed', active);
    $('fullscreenToggle').setAttribute('aria-label', active ? 'Thoát toàn màn hình' : 'Bật toàn màn hình');
});
$('pageForm').addEventListener('submit', event => { event.preventDefault(); goToPage($('pageInput').value); });
$('previousPage').addEventListener('click', () => goToPage(currentPage - 1));
$('nextPage').addEventListener('click', () => goToPage(currentPage + 1));
$('saveButton').addEventListener('click', () => saveProgress(true));
$('sidebarToggle').addEventListener('click', () => setSidebar($('pageSidebar').hidden));
$('sidebarClose').addEventListener('click', () => setSidebar(false));
$('searchToggle').addEventListener('click', () => setSearch($('searchPanel').hidden));
$('searchClose').addEventListener('click', () => setSearch(false));
$('searchPanel').addEventListener('submit', event => { event.preventDefault(); find(true); });
$('searchPrevious').addEventListener('click', () => find(true, true));
$('searchInput').addEventListener('input', () => { clearTimeout(searchTimer); searchTimer = setTimeout(() => find(), 300); });
$('zoomSelect').addEventListener('change', event => {
    if (event.target.value !== 'custom') viewer.currentScaleValue = event.target.value;
});
function zoom(factor) {
    if (reflowMode) {
        adjustReflowFont(factor > 1 ? 2 : -2);
        return;
    }
    if (ready) viewer.currentScaleValue = Math.min(4, Math.max(.25, viewer.currentScale * factor));
}
$('zoomIn').addEventListener('click', () => zoom(1.2));
$('zoomOut').addEventListener('click', () => zoom(1 / 1.2));
$('retryButton').addEventListener('click', () => location.reload());
document.addEventListener('visibilitychange', () => { if (document.hidden) void saveProgress(); });
window.addEventListener('pagehide', () => { void saveProgress(); });
if (!allowDownload) {
    container?.addEventListener('contextmenu', event => event.preventDefault());
    $('reflowContainer')?.addEventListener('contextmenu', event => event.preventDefault());
}
document.addEventListener('keydown', event => {
    const key = (event.key || '').toLowerCase();
    if (!allowDownload && (event.ctrlKey || event.metaKey) && (key === 's' || key === 'p')) {
        event.preventDefault();
        return;
    }
    if (!ready) return;
    if ((event.ctrlKey || event.metaKey) && key === 'f') {
        event.preventDefault(); setSearch(true); return;
    }
    if (event.key === 'Escape') {
        if (!$('searchPanel').hidden) setSearch(false);
        else if (!$('pageSidebar').hidden) setSidebar(false);
        return;
    }
    if (event.target.closest('input, select, textarea, button, a, [contenteditable="true"]') || event.ctrlKey || event.metaKey || event.altKey) return;
    if (event.key === 'ArrowLeft') { event.preventDefault(); goToPage(currentPage - 1); }
    if (event.key === 'ArrowRight') { event.preventDefault(); goToPage(currentPage + 1); }
});

function showError(message) {
    ready = false;
    clearTimeout(saveTimer);
    controls.forEach(control => { control.disabled = true; });
    $('loadingPanel').hidden = true;
    $('errorPanel').hidden = false;
    $('errorMessage').textContent = message;
    container.setAttribute('aria-busy', 'false');
}

async function initialize() {
    try {
        // Import in order: the viewer component uses the core's global API.
        const pdfjs = await import('../lib/pdfjs/build/pdf.mjs');
        pdfjs.GlobalWorkerOptions.workerSrc = new URL('../lib/pdfjs/build/pdf.worker.mjs', import.meta.url).href;
        const { EventBus, PDFViewer, PDFLinkService, PDFFindController } = await import('../lib/pdfjs/web/pdf_viewer.mjs');
        eventBus = new EventBus();
        const linkService = new PDFLinkService({ eventBus, externalLinkTarget: 2, externalLinkRel: 'noopener noreferrer' });
        const findController = new PDFFindController({ eventBus, linkService });
        viewer = new PDFViewer({
            container, viewer: $('viewer'), eventBus, linkService, findController,
            imageResourcesPath: new URL('../lib/pdfjs/web/images/', import.meta.url).href,
            annotationEditorMode: -1, maxCanvasPixels: 16777216
        });
        linkService.setViewer(viewer);
        eventBus.on('pagesinit', () => {
            viewer.currentScaleValue = 'page-width';
            const urlParams = new URLSearchParams(window.location.search);
            const queryPage = parseInt(urlParams.get('page'), 10);
            const initial = (!isNaN(queryPage) && queryPage > 0)
                ? Math.min(pdfDocument.numPages, queryPage)
                : Math.min(pdfDocument.numPages, Math.max(1, Number(root.dataset.initialPage) || 1));
            viewer.currentPageNumber = initial;
            controls.forEach(control => { control.disabled = false; });
            ready = true;
            updatePage(initial);
        });
        eventBus.on('pagechanging', ({ pageNumber }) => { if (ready) updatePage(pageNumber); });
        eventBus.on('pagerendered', ({ error }) => {
            if (error) {
                showError(allowDownload
                    ? 'Không thể hiển thị trang sách này. Hãy thử tải lại hoặc tải PDF để đọc.'
                    : 'Không thể hiển thị trang sách này. Hãy thử tải lại trang.');
                return;
            }
            $('loadingPanel').hidden = true;
            container.setAttribute('aria-busy', 'false');
        });
        eventBus.on('scalechanging', ({ scale, presetValue }) => {
            const value = presetValue || String(scale);
            const option = [...$('zoomSelect').options].find(item => item.value === value);
            if (option) $('zoomSelect').value = value;
            else {
                $('customZoom').textContent = `${Math.round(scale * 100)}%`;
                $('customZoom').hidden = false;
                $('zoomSelect').value = 'custom';
            }
        });
        eventBus.on('updatefindmatchescount', ({ matchesCount }) => updateMatches(matchesCount));
        eventBus.on('updatefindcontrolstate', ({ state, matchesCount }) => {
            updateMatches(matchesCount);
            if (state === 1) $('searchStatus').textContent = 'Không tìm thấy. PDF ảnh cần OCR để tìm kiếm.';
            if (state === 3) $('searchStatus').textContent = 'Đang tìm…';
        });
        const libraryUrl = new URL('../lib/pdfjs/', import.meta.url);
        const streamToken = root.dataset.streamToken || '';
        const httpHeaders = streamToken ? { 'X-Reader-Stream-Token': streamToken } : undefined;
        const task = pdfjs.getDocument({
            url: root.dataset.pdfUrl,
            httpHeaders,
            withCredentials: true,
            cMapUrl: new URL('cmaps/', libraryUrl).href, cMapPacked: true,
            standardFontDataUrl: new URL('standard_fonts/', libraryUrl).href,
            wasmUrl: new URL('wasm/', libraryUrl).href,
            iccUrl: new URL('iccs/', libraryUrl).href,
            isEvalSupported: false
        });
        task.onProgress = ({ loaded, total }) => {
            if (total > 0) $('loadingStatus').textContent = `Đang tải sách… ${Math.min(100, Math.round(loaded / total * 100))}%`;
        };
        task.onPassword = (_updatePassword, reason) => {
            showError(allowDownload
                ? 'Sách PDF được bảo vệ bằng mật khẩu. Vui lòng tải PDF để mở bằng ứng dụng đọc sách.'
                : 'Tài liệu PDF này đang được bảo vệ bằng mật khẩu và chỉ hỗ trợ đọc trực tuyến.');
            void task.destroy();
        };
        pdfDocument = await task.promise;
        $('pageCount').textContent = pdfDocument.numPages;
        $('pageInput').max = pdfDocument.numPages;
        linkService.setDocument(pdfDocument);
        viewer.setDocument(pdfDocument);
    } catch (error) {
        console.error('Không thể khởi tạo trình đọc PDF:', error);
        if ($('errorPanel').hidden) {
            showError(allowDownload
                ? 'Không tải được sách. Hãy kiểm tra kết nối, phiên đăng nhập hoặc thử tải PDF.'
                : 'Không tải được sách. Hãy kiểm tra kết nối hoặc phiên đăng nhập rồi thử lại.');
        }
    }
}
void initialize();
