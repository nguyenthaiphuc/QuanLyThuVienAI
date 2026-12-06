/**
 * Chatbot Client Logic - Quản lý split-pane kéo co, stream AI và trích dẫn PDF
 */
(function () {
    const STORAGE_KEYS = {
        history: "library_chat_history",
        active: "library_chat_active",
        desktopWidth: "library_chat_desktop_width",
        mobileReaderPct: "library_chat_mobile_reader_pct",
        mobileSheetPct: "library_chat_mobile_sheet_pct"
    };

    function formatMarkdown(text) {
        if (!text) return "";
        let html = text
            .replace(/&/g, "&amp;")
            .replace(/</g, "&lt;")
            .replace(/>/g, "&gt;")
            .replace(/"/g, "&quot;")
            .replace(/'/g, "&#39;");

        html = html.replace(/\*\*(.*?)\*\*/g, "<strong>$1</strong>");
        html = html.replace(/\*(.*?)\*/g, "<em>$1</em>");
        html = html.replace(/\[([^[\]]+)\]\(((?:[^()]+|\([^()]*\))*)\)/g, (match, label, url) => {
            const trimmed = (url || "").trim().replace(/["'<>]/g, "");
            if (!/^(https?:\/\/|\/)/i.test(trimmed)) {
                return label;
            }
            return `<a href="${trimmed}" target="_blank" rel="noopener noreferrer">${label}</a>`;
        });
        html = html.replace(/\n\n/g, "<br><br>").replace(/\n/g, "<br>");
        return html;
    }

    function matchReaderJump(href, currentBookId) {
        const match = (href || "").match(/\/Books\/Read\/(\d+)(?:\?page=(\d+))?/i);
        if (match) {
            const targetBookId = Number(match[1]);
            const targetPage = match[2] ? Number(match[2]) : 1;
            if (currentBookId && currentBookId === targetBookId) {
                return { handled: true, targetBookId, targetPage };
            }
        }
        return { handled: false };
    }

    function clampDesktopWidth(width, viewportWidth) {
        const minW = 300;
        const maxW = Math.max(minW, Math.min(720, (Number(viewportWidth) || 1200) - 300));
        const val = Number(width) || 400;
        return Math.round(Math.max(minW, Math.min(maxW, val)));
    }

    function computeMobilePaneHeight(viewportHeight, pct, isReader) {
        const vh = Math.max(320, Number(viewportHeight) || 740);
        const minChat = isReader
            ? Math.min(200, Math.round(vh * 0.48))
            : Math.min(240, Math.round(vh * 0.58));
        const maxChat = isReader
            ? Math.max(minChat, vh - 125)
            : Math.max(minChat, Math.round(vh * 0.92));
        const fallbackPct = isReader ? 44 : 68;
        const ratio = Number.isFinite(Number(pct)) ? Number(pct) : fallbackPct;
        const target = Math.round((vh * ratio) / 100);
        return Math.max(minChat, Math.min(maxChat, target));
    }

    function composeVoiceTranscript(baseText, spokenText) {
        const prefix = (baseText || "").trim();
        const spoken = (spokenText || "").trim();
        if (!prefix) return spoken;
        if (!spoken) return prefix;
        return `${prefix} ${spoken}`;
    }

    function pickSupportedAudioMimeType(recorderCtor) {
        const ctor = recorderCtor || (typeof window !== "undefined" ? window.MediaRecorder : null);
        if (!ctor || typeof ctor.isTypeSupported !== "function") {
            return "";
        }
        const candidates = [
            "audio/webm;codecs=opus",
            "audio/webm",
            "audio/mp4",
            "audio/ogg;codecs=opus",
            "audio/wav"
        ];
        for (const candidate of candidates) {
            if (ctor.isTypeSupported(candidate)) {
                return candidate;
            }
        }
        return "";
    }

    function getAudioFileName(mimeType) {
        const lower = (mimeType || "").toLowerCase();
        if (lower.includes("mp4") || lower.includes("m4a") || lower.includes("aac")) return "recording.m4a";
        if (lower.includes("ogg")) return "recording.ogg";
        if (lower.includes("wav")) return "recording.wav";
        return "recording.webm";
    }

    function formatRecordingDuration(totalSeconds) {
        const sec = Math.max(0, Math.floor(Number(totalSeconds) || 0));
        const mm = String(Math.floor(sec / 60)).padStart(2, "0");
        const ss = String(sec % 60).padStart(2, "0");
        return `${mm}:${ss}`;
    }

    function mapMicrophoneError(err) {
        const name = err?.name || "";
        if (name === "NotAllowedError" || name === "PermissionDeniedError") {
            return "Chưa cấp quyền Micro cho trình duyệt.";
        }
        if (name === "NotFoundError" || name === "DevicesNotFoundError") {
            return "Không tìm thấy thiết bị Micro.";
        }
        if (name === "NotReadableError" || name === "TrackStartError") {
            return "Micro đang được ứng dụng khác sử dụng.";
        }
        if (name === "SecurityError") {
            return "Trình duyệt chặn Micro ngoài kết nối bảo mật HTTPS.";
        }
        return "Không thể truy cập Micro trên thiết bị này.";
    }

    window.__libraryChatCore = {
        formatMarkdown,
        matchReaderJump,
        clampDesktopWidth,
        computeMobilePaneHeight,
        composeVoiceTranscript,
        pickSupportedAudioMimeType,
        getAudioFileName,
        formatRecordingDuration,
        mapMicrophoneError
    };

    const toggleBtn = document.getElementById("chatbot-toggle-btn");
    const closeBtn = document.getElementById("btn-chat-close");
    const resetBtn = document.getElementById("btn-chat-reset");
    const chatPanel = document.getElementById("chat-panel");
    const resizeHandle = document.getElementById("chat-resize-handle");
    const iconOpen = document.getElementById("chat-icon-open");
    const iconClose = document.getElementById("chat-icon-close");
    const messagesBox = document.getElementById("chat-messages");
    const chatInput = document.getElementById("chat-input");
    const sendBtn = document.getElementById("btn-chat-send");
    const voiceBtn = document.getElementById("btn-chat-voice");
    const voiceBar = document.getElementById("chat-voice-bar");
    const voiceStatus = document.getElementById("chat-voice-status");
    const voiceStopBtn = document.getElementById("btn-voice-stop");
    const voiceCancelBtn = document.getElementById("btn-voice-cancel");
    const typingIndicator = document.getElementById("typing-indicator");
    const readerChatToggle = document.getElementById("readerChatToggle");
    const quickMenuDrawer = document.getElementById("quick-menu-drawer");
    const btnQuickMenuToggle = document.getElementById("btn-quick-menu-toggle");
    const btnCloseDrawer = document.getElementById("btn-close-drawer");

    if (!toggleBtn || !chatPanel) return;

    let chatHistory = [];
    let isGenerating = false;
    let isChatbotOnline = !(chatInput && chatInput.disabled);
    let isSpeechOnline = isChatbotOnline;
    let voiceState = "idle"; // "idle" | "recording" | "transcribing"
    let lastStatusSync = 0;

    function readStorage(key, fallback) {
        try {
            const val = localStorage.getItem(key);
            return val === null ? fallback : val;
        } catch {
            return fallback;
        }
    }

    function writeStorage(key, value) {
        try {
            localStorage.setItem(key, String(value));
        } catch { }
    }

    function isReaderPage() {
        return document.body.classList.contains("reader-page");
    }

    function isCompactViewport() {
        return typeof window.matchMedia === "function" && window.matchMedia("(max-width: 991.98px)").matches;
    }

    function isChatOpen() {
        return chatPanel.style.display === "flex";
    }

    function syncPaneDimensions(notifyReaderLayout = false) {
        const rootStyle = document.documentElement.style;
        if (!isChatOpen()) {
            rootStyle.removeProperty("--app-vh");
            return;
        }

        const vh = Math.round(window.visualViewport?.height || window.innerHeight || 740);
        const vw = Math.round(window.innerWidth || 1280);
        rootStyle.setProperty("--app-vh", `${vh}px`);

        if (isCompactViewport()) {
            if (isReaderPage()) {
                const savedPct = Number(readStorage(STORAGE_KEYS.mobileReaderPct, 44));
                const h = computeMobilePaneHeight(vh, savedPct, true);
                rootStyle.setProperty("--reader-chat-height", `${h}px`);
            } else {
                const savedPct = Number(readStorage(STORAGE_KEYS.mobileSheetPct, 68));
                const h = computeMobilePaneHeight(vh, savedPct, false);
                rootStyle.setProperty("--sheet-chat-height", `${h}px`);
            }
        } else if (isReaderPage()) {
            const savedWidth = Number(readStorage(STORAGE_KEYS.desktopWidth, 400));
            const w = clampDesktopWidth(savedWidth, vw);
            rootStyle.setProperty("--reader-chat-width", `${w}px`);
        }

        if (notifyReaderLayout && isReaderPage()) {
            window.dispatchEvent(new CustomEvent("reader:layoutchange", { detail: { chatOpen: true } }));
        }
    }

    function syncReaderSplitLayout(isOpen) {
        if (readerChatToggle) {
            readerChatToggle.setAttribute("aria-expanded", String(isOpen));
        }
        if (!isReaderPage()) return;
        document.body.classList.toggle("reader-chat-open", isOpen);
        syncPaneDimensions(false);
        window.dispatchEvent(new CustomEvent("reader:layoutchange", { detail: { chatOpen: isOpen } }));
    }

    async function syncChatbotStatus(force = false) {
        const now = Date.now();
        if (!force && (now - lastStatusSync < 10000)) return;
        lastStatusSync = now;

        try {
            const res = await fetch("/api/chat/status", {
                cache: "no-store",
                headers: { "Accept": "application/json" }
            });
            if (!res.ok) return;
            const data = await res.json();
            isChatbotOnline = !!data.isEnabled;
            isSpeechOnline = data.isSpeechEnabled === undefined ? isChatbotOnline : !!data.isSpeechEnabled;

            const statusDot = document.getElementById("chat-status-dot");
            const statusText = document.getElementById("chat-status-text");
            const alertBox = document.getElementById("chat-maintenance-alert");
            const alertText = document.getElementById("chat-maintenance-text");

            if (statusDot) statusDot.style.background = isChatbotOnline ? "#4ade80" : "#f59e0b";
            if (statusText) {
                statusText.textContent = isChatbotOnline ? "Trực tuyến • Tra cứu ngữ nghĩa" : "Tạm bảo trì";
                statusText.className = isChatbotOnline ? "" : "text-warning fw-semibold";
            }

            if (alertBox) {
                if (isChatbotOnline) {
                    alertBox.style.display = "none";
                    alertBox.classList.remove("active");
                } else {
                    alertBox.style.display = "block";
                    alertBox.classList.add("active");
                    if (alertText && data.maintenanceMessage) {
                        alertText.textContent = data.maintenanceMessage;
                    }
                }
            }

            if (chatInput) {
                chatInput.disabled = !isChatbotOnline;
                chatInput.placeholder = isChatbotOnline
                    ? "Hỏi về sách hoặc nhấn micro..."
                    : (data.maintenanceMessage || "Hệ thống đang tạm bảo trì...");
            }
            if (sendBtn) sendBtn.disabled = !isChatbotOnline || isGenerating || voiceState !== "idle";
            if (voiceBtn) voiceBtn.disabled = !isSpeechOnline || isGenerating || voiceState === "transcribing";
            if (btnQuickMenuToggle) btnQuickMenuToggle.disabled = !isChatbotOnline;
        } catch (err) {
            console.warn("Không thể đồng bộ trạng thái Chatbot:", err);
        }
    }

    function scrollToBottom() {
        if (messagesBox) messagesBox.scrollTop = messagesBox.scrollHeight;
    }

    function openChat() {
        chatPanel.style.display = "flex";
        document.body.classList.add("library-chat-open");
        if (iconOpen) iconOpen.style.display = "none";
        if (iconClose) iconClose.style.display = "inline";
        syncReaderSplitLayout(true);
        syncPaneDimensions(false);
        try { sessionStorage.setItem(STORAGE_KEYS.active, "true"); } catch { }
        syncChatbotStatus(true);
        if (!isCompactViewport()) {
            setTimeout(() => chatInput?.focus(), 150);
        }
        scrollToBottom();
    }

    function closeChat() {
        cancelVoiceCapture();
        chatPanel.style.display = "none";
        document.body.classList.remove("library-chat-open");
        document.documentElement.style.removeProperty("--app-vh");
        if (iconOpen) iconOpen.style.display = "inline";
        if (iconClose) iconClose.style.display = "none";
        syncReaderSplitLayout(false);
        closeQuickMenu();
        try { sessionStorage.setItem(STORAGE_KEYS.active, "false"); } catch { }
    }

    function toggleQuickMenu() {
        if (!quickMenuDrawer) return;
        if (quickMenuDrawer.style.display === "block") {
            closeQuickMenu();
        } else {
            quickMenuDrawer.style.display = "block";
            btnQuickMenuToggle?.classList.add("active");
        }
    }

    function closeQuickMenu() {
        if (!quickMenuDrawer) return;
        quickMenuDrawer.style.display = "none";
        btnQuickMenuToggle?.classList.remove("active");
    }

    function appendMessage(role, text) {
        const row = document.createElement("div");
        row.className = `msg-row ${role}`;

        const bubble = document.createElement("div");
        bubble.className = "msg-bubble";
        if (role === "user") {
            bubble.textContent = text;
        } else {
            bubble.innerHTML = formatMarkdown(text);
        }

        row.appendChild(bubble);
        messagesBox?.insertBefore(row, typingIndicator);
        scrollToBottom();
        return bubble;
    }

    function saveHistory() {
        try {
            const bounded = chatHistory.slice(-20);
            sessionStorage.setItem(STORAGE_KEYS.history, JSON.stringify(bounded));
        } catch { }
    }

    function loadHistory() {
        try {
            const raw = sessionStorage.getItem(STORAGE_KEYS.history);
            if (!raw) return;
            const saved = JSON.parse(raw);
            if (Array.isArray(saved) && saved.length > 0) {
                chatHistory = saved;
                saved.forEach(msg => {
                    appendMessage(msg.role === "user" ? "user" : "bot", msg.text);
                });
            }
        } catch {
            chatHistory = [];
        }
    }

    // ---- Drag-to-Resize Controller (Desktop Reader Left/Right + Compact Top/Bottom) ----
    function initResizeHandle() {
        if (!resizeHandle) return;
        let dragging = false;

        function applyDragPoint(clientX, clientY) {
            const vw = Math.round(window.innerWidth || 1280);
            const vh = Math.round(window.visualViewport?.height || window.innerHeight || 740);
            const rootStyle = document.documentElement.style;

            if (isCompactViewport()) {
                const rawHeight = vh - clientY;
                const pct = Math.round((rawHeight / vh) * 100);
                const clampedHeight = computeMobilePaneHeight(vh, pct, isReaderPage());
                const effectivePct = Math.round((clampedHeight / vh) * 100);
                if (isReaderPage()) {
                    rootStyle.setProperty("--reader-chat-height", `${clampedHeight}px`);
                    writeStorage(STORAGE_KEYS.mobileReaderPct, effectivePct);
                } else {
                    rootStyle.setProperty("--sheet-chat-height", `${clampedHeight}px`);
                    writeStorage(STORAGE_KEYS.mobileSheetPct, effectivePct);
                }
            } else if (isReaderPage()) {
                const w = clampDesktopWidth(vw - clientX, vw);
                rootStyle.setProperty("--reader-chat-width", `${w}px`);
                writeStorage(STORAGE_KEYS.desktopWidth, w);
            }
        }

        resizeHandle.addEventListener("pointerdown", function (e) {
            if (e.button !== undefined && e.button !== 0) return;
            e.preventDefault();
            dragging = true;
            document.body.classList.add("chat-resizing");
            resizeHandle.setPointerCapture?.(e.pointerId);
        });

        window.addEventListener("pointermove", function (e) {
            if (!dragging) return;
            applyDragPoint(e.clientX, e.clientY);
        });

        function finishDrag(e) {
            if (!dragging) return;
            dragging = false;
            document.body.classList.remove("chat-resizing");
            if (e?.pointerId !== undefined) {
                try { resizeHandle.releasePointerCapture?.(e.pointerId); } catch { }
            }
            if (isReaderPage()) {
                window.dispatchEvent(new CustomEvent("reader:layoutchange", { detail: { chatOpen: true } }));
            }
        }

        window.addEventListener("pointerup", finishDrag);
        window.addEventListener("pointercancel", finishDrag);

        resizeHandle.addEventListener("keydown", function (e) {
            const vw = Math.round(window.innerWidth || 1280);
            const vh = Math.round(window.visualViewport?.height || window.innerHeight || 740);
            const rootStyle = document.documentElement.style;

            if (isCompactViewport() && (e.key === "ArrowUp" || e.key === "ArrowDown")) {
                e.preventDefault();
                const storageKey = isReaderPage() ? STORAGE_KEYS.mobileReaderPct : STORAGE_KEYS.mobileSheetPct;
                const currentPct = Number(readStorage(storageKey, isReaderPage() ? 44 : 68));
                const nextPct = currentPct + (e.key === "ArrowUp" ? 6 : -6);
                const h = computeMobilePaneHeight(vh, nextPct, isReaderPage());
                const effectivePct = Math.round((h / vh) * 100);
                rootStyle.setProperty(isReaderPage() ? "--reader-chat-height" : "--sheet-chat-height", `${h}px`);
                writeStorage(storageKey, effectivePct);
                if (isReaderPage()) {
                    window.dispatchEvent(new CustomEvent("reader:layoutchange", { detail: { chatOpen: true } }));
                }
            } else if (!isCompactViewport() && isReaderPage() && (e.key === "ArrowLeft" || e.key === "ArrowRight")) {
                e.preventDefault();
                const currentW = Number(readStorage(STORAGE_KEYS.desktopWidth, 400));
                const nextW = clampDesktopWidth(currentW + (e.key === "ArrowLeft" ? 32 : -32), vw);
                rootStyle.setProperty("--reader-chat-width", `${nextW}px`);
                writeStorage(STORAGE_KEYS.desktopWidth, nextW);
                window.dispatchEvent(new CustomEvent("reader:layoutchange", { detail: { chatOpen: true } }));
            }
        });
    }

    function autoResizeChatInput() {
        if (!chatInput || !chatInput.style) return;
        chatInput.style.height = "auto";
        const baseHeight = isCompactViewport() ? 36 : 38;
        const next = Math.max(baseHeight, Math.min(112, chatInput.scrollHeight || baseHeight));
        chatInput.style.height = `${next}px`;
    }

    // ---- Gemini Audio Speech-to-Text (MediaRecorder -> /api/chat/transcribe) ----
    const MAX_CLIENT_AUDIO_BYTES = 8 * 1024 * 1024;
    const MAX_RECORD_SECONDS = 180;
    const STT_UPLOAD_TIMEOUT_MS = 35000;

    let mediaRecorder = null;
    let mediaStream = null;
    let recordedChunks = [];
    let recordedBytes = 0;
    let recordedMimeType = "";
    let recordTimerInterval = null;
    let voiceBannerTimer = null;
    let transcribeAbortController = null;
    let voiceCaptureCancelled = false;

    function isAudioCaptureSupported() {
        return typeof window !== "undefined" &&
            typeof window.MediaRecorder !== "undefined" &&
            typeof navigator !== "undefined" &&
            !!(navigator.mediaDevices && typeof navigator.mediaDevices.getUserMedia === "function");
    }

    function stopMediaStreamTracks() {
        if (!mediaStream) return;
        try {
            const tracks = mediaStream.getTracks?.() || [];
            for (const track of tracks) {
                track.stop?.();
            }
        } catch { }
        mediaStream = null;
    }

    function setVoiceUiState(nextState, message = "", barMode = "info") {
        voiceState = nextState;
        clearTimeout(voiceBannerTimer);

        if (voiceBtn) {
            voiceBtn.classList.toggle("listening", nextState === "recording");
            voiceBtn.classList.toggle("processing", nextState === "transcribing");
            voiceBtn.setAttribute("aria-pressed", String(nextState === "recording"));
            voiceBtn.title = nextState === "recording"
                ? "Dừng ghi âm và chuyển thành văn bản"
                : nextState === "transcribing"
                    ? "Đang chuyển giọng nói thành văn bản..."
                    : "Nhập bằng giọng nói (STT)";
            voiceBtn.disabled = !isSpeechOnline || isGenerating || nextState === "transcribing";
        }

        if (sendBtn) {
            sendBtn.disabled = !isChatbotOnline || isGenerating || nextState !== "idle";
        }

        if (voiceStopBtn) {
            voiceStopBtn.hidden = nextState !== "recording";
            voiceStopBtn.disabled = nextState !== "recording";
        }

        if (voiceBar && voiceStatus) {
            if (!message) {
                voiceBar.hidden = true;
                voiceBar.classList.remove("is-listening", "is-error");
            } else {
                voiceBar.hidden = false;
                voiceBar.classList.remove("is-listening", "is-error");
                if (barMode === "listening") voiceBar.classList.add("is-listening");
                else if (barMode === "error") voiceBar.classList.add("is-error");
                voiceStatus.textContent = message;
            }
        }
    }

    function showTemporaryVoiceMessage(message, isError = false, durationMs = 4000) {
        setVoiceUiState("idle", message, isError ? "error" : "info");
        voiceBannerTimer = setTimeout(() => {
            if (voiceState === "idle") {
                setVoiceUiState("idle", "");
            }
        }, durationMs);
    }

    function clearRecordingTimers() {
        clearInterval(recordTimerInterval);
        recordTimerInterval = null;
    }

    function cancelVoiceCapture() {
        voiceCaptureCancelled = true;
        clearRecordingTimers();
        clearTimeout(voiceBannerTimer);
        if (transcribeAbortController) {
            try { transcribeAbortController.abort(); } catch { }
            transcribeAbortController = null;
        }
        if (mediaRecorder && mediaRecorder.state && mediaRecorder.state !== "inactive") {
            try { mediaRecorder.stop(); } catch { }
        }
        mediaRecorder = null;
        recordedChunks = [];
        recordedBytes = 0;
        stopMediaStreamTracks();
        setVoiceUiState("idle", "");
    }

    async function transcribeCapturedAudio(chunks, mimeType) {
        const blob = new Blob(chunks, { type: mimeType || "audio/webm" });
        if (blob.size === 0) {
            showTemporaryVoiceMessage("Không thu được dữ liệu âm thanh từ micro.", true);
            return;
        }
        if (blob.size > MAX_CLIENT_AUDIO_BYTES) {
            showTemporaryVoiceMessage("Đoạn ghi âm vượt quá giới hạn 8 MB.", true);
            return;
        }

        setVoiceUiState("transcribing", "Đang chuyển giọng nói thành văn bản...", "info");
        const controller = new AbortController();
        transcribeAbortController = controller;
        let timedOut = false;
        const timeoutId = setTimeout(() => {
            timedOut = true;
            controller.abort();
        }, STT_UPLOAD_TIMEOUT_MS);

        try {
            const formData = new FormData();
            formData.append("audio", blob, getAudioFileName(mimeType));
            if (mimeType) {
                formData.append("mimeType", mimeType);
            }
            if (window.currentReadingBookId) {
                formData.append("bookId", String(window.currentReadingBookId));
            }

            const response = await fetch("/api/chat/transcribe", {
                method: "POST",
                body: formData,
                signal: controller.signal
            });

            const payload = await response.json().catch(() => ({}));
            if (voiceCaptureCancelled) return;

            if (!response.ok || !payload.success) {
                const errMsg = payload.message || (response.status === 429
                    ? "Bạn thao tác quá nhanh, vui lòng đợi vài giây rồi thử lại."
                    : "Không thể chuyển giọng nói thành văn bản.");
                showTemporaryVoiceMessage(errMsg, true, 4500);
                return;
            }

            const transcript = (payload.text || "").trim();
            if (!transcript) {
                showTemporaryVoiceMessage("Không nghe rõ nội dung giọng nói.", true);
                return;
            }

            if (chatInput) {
                chatInput.value = composeVoiceTranscript(chatInput.value, transcript);
                autoResizeChatInput();
                chatInput.scrollTop = chatInput.scrollHeight;
                if (!isCompactViewport()) {
                    chatInput.focus();
                }
            }
            showTemporaryVoiceMessage("Đã chuyển thành văn bản — xem và sửa trước khi gửi.", false, 3500);
        } catch (err) {
            if (voiceCaptureCancelled) return;
            if (err?.name === "AbortError" && timedOut) {
                showTemporaryVoiceMessage("Quá thời gian xử lý giọng nói, vui lòng thử lại.", true, 4500);
            } else if (err?.name !== "AbortError") {
                showTemporaryVoiceMessage("Lỗi kết nối khi chuyển giọng nói.", true, 4500);
            }
        } finally {
            clearTimeout(timeoutId);
            if (transcribeAbortController === controller) {
                transcribeAbortController = null;
            }
            if (voiceState === "transcribing") {
                setVoiceUiState("idle", "");
            }
        }
    }

    function stopAndTranscribeRecording() {
        clearRecordingTimers();
        if (!mediaRecorder || mediaRecorder.state === "inactive") {
            stopMediaStreamTracks();
            setVoiceUiState("idle", "");
            return;
        }
        try {
            mediaRecorder.stop();
        } catch {
            stopMediaStreamTracks();
            showTemporaryVoiceMessage("Không thể kết thúc đoạn ghi âm.", true);
        }
    }

    async function startVoiceRecording() {
        if (!isAudioCaptureSupported() || isGenerating || !isSpeechOnline || voiceState !== "idle") return;
        if (window.isSecureContext === false) {
            showTemporaryVoiceMessage("Trình duyệt yêu cầu HTTPS hoặc localhost để bật Micro.", true, 4500);
            return;
        }

        closeQuickMenu();
        voiceCaptureCancelled = false;
        recordedChunks = [];
        recordedBytes = 0;

        setVoiceUiState("transcribing", "Đang xin quyền Micro...", "info");

        try {
            mediaStream = await navigator.mediaDevices.getUserMedia({ audio: true });
        } catch (err) {
            stopMediaStreamTracks();
            showTemporaryVoiceMessage(mapMicrophoneError(err), true, 4500);
            return;
        }

        if (voiceCaptureCancelled) {
            stopMediaStreamTracks();
            return;
        }

        try {
            recordedMimeType = pickSupportedAudioMimeType(window.MediaRecorder);
            const recorderOptions = recordedMimeType ? { mimeType: recordedMimeType } : undefined;
            const recorder = new window.MediaRecorder(mediaStream, recorderOptions);
            mediaRecorder = recorder;
            const effectiveMime = recorder.mimeType || recordedMimeType || "audio/webm";

            recorder.ondataavailable = function (event) {
                if (!event?.data || event.data.size <= 0 || voiceCaptureCancelled) return;
                if (recordedBytes + event.data.size > MAX_CLIENT_AUDIO_BYTES) {
                    stopAndTranscribeRecording();
                    return;
                }
                recordedChunks.push(event.data);
                recordedBytes += event.data.size;
            };

            recorder.onstop = function () {
                clearRecordingTimers();
                const chunksToProcess = recordedChunks.slice();
                const wasCancelled = voiceCaptureCancelled;
                recordedChunks = [];
                recordedBytes = 0;
                mediaRecorder = null;
                stopMediaStreamTracks();

                if (wasCancelled) return;
                void transcribeCapturedAudio(chunksToProcess, effectiveMime);
            };

            recorder.onerror = function () {
                cancelVoiceCapture();
                showTemporaryVoiceMessage("Lỗi trong quá trình thu âm từ Micro.", true, 4000);
            };

            let elapsedSeconds = 0;
            setVoiceUiState("recording", `Đang ghi âm ${formatRecordingDuration(0)} • Nhấn Xong để chép`, "listening");
            recordTimerInterval = setInterval(() => {
                elapsedSeconds += 1;
                if (elapsedSeconds >= MAX_RECORD_SECONDS) {
                    stopAndTranscribeRecording();
                    return;
                }
                if (voiceState === "recording" && voiceStatus) {
                    voiceStatus.textContent = `Đang ghi âm ${formatRecordingDuration(elapsedSeconds)} • Nhấn Xong để chép`;
                }
            }, 1000);

            recorder.start(500);
        } catch {
            cancelVoiceCapture();
            showTemporaryVoiceMessage("Trình duyệt không hỗ trợ ghi âm định dạng này.", true, 4500);
        }
    }

    function initVoiceInput() {
        if (!voiceBtn) return;
        if (!isAudioCaptureSupported()) {
            voiceBtn.hidden = true;
            return;
        }

        voiceBtn.hidden = false;
        voiceBtn.disabled = !isSpeechOnline;

        voiceBtn.addEventListener("click", function () {
            if (voiceState === "recording") {
                stopAndTranscribeRecording();
            } else if (voiceState === "idle") {
                void startVoiceRecording();
            }
        });

        voiceStopBtn?.addEventListener("click", function () {
            if (voiceState === "recording") {
                stopAndTranscribeRecording();
            }
        });

        voiceCancelBtn?.addEventListener("click", function () {
            cancelVoiceCapture();
        });
    }

    // ---- Chat Sending & Streaming ----
    async function handleSendMessage(query) {
        const text = (query || chatInput?.value || "").trim();
        if (!text || isGenerating || voiceState !== "idle") return;

        clearTimeout(voiceBannerTimer);
        setVoiceUiState("idle", "");
        closeQuickMenu();
        if (chatInput) {
            chatInput.value = "";
            autoResizeChatInput();
        }
        appendMessage("user", text);
        chatHistory.push({ role: "user", text: text });
        saveHistory();

        isGenerating = true;
        if (sendBtn) sendBtn.disabled = true;
        if (voiceBtn) voiceBtn.disabled = true;
        if (typingIndicator) typingIndicator.style.display = "flex";
        scrollToBottom();

        const botBubble = appendMessage("bot", "");
        let fullBotText = "";
        let isErrorMessage = false;

        try {
            const response = await fetch("/api/chat/stream", {
                method: "POST",
                headers: { "Content-Type": "application/json" },
                body: JSON.stringify({
                    messages: chatHistory,
                    bookId: window.currentReadingBookId || null,
                    currentPage: window.currentReadingPage || null
                })
            });

            if (!response.ok) {
                throw new Error(`Lỗi máy chủ (${response.status})`);
            }

            const reader = response.body.getReader();
            const decoder = new TextDecoder("utf-8");
            let buffer = "";

            while (true) {
                const { done, value } = await reader.read();
                if (done) break;

                buffer += decoder.decode(value, { stream: true });
                const lines = buffer.split("\n\n");
                buffer = lines.pop() || "";

                for (const line of lines) {
                    if (line.startsWith("data: ")) {
                        const jsonStr = line.substring(6).trim();
                        if (jsonStr) {
                            try {
                                const parsed = JSON.parse(jsonStr);
                                if (parsed.isError) {
                                    isErrorMessage = true;
                                    fullBotText += parsed.text;
                                    botBubble.innerHTML = `<span class="text-danger">${formatMarkdown(fullBotText)}</span>`;
                                    scrollToBottom();
                                    if (parsed.text && (parsed.text.includes("bảo trì") || parsed.text.includes("Gemini"))) {
                                        syncChatbotStatus(true);
                                    }
                                } else if (parsed.text) {
                                    fullBotText += parsed.text;
                                    botBubble.innerHTML = formatMarkdown(fullBotText);
                                    scrollToBottom();
                                }
                            } catch { }
                        }
                    }
                }
            }

            if (!fullBotText) {
                botBubble.innerHTML = "Tôi đã tiếp nhận yêu cầu của bạn.";
            }

            if (!isErrorMessage && fullBotText) {
                chatHistory.push({ role: "assistant", text: fullBotText });
                saveHistory();
            }
        } catch (err) {
            botBubble.innerHTML = `<span class="text-danger">Không thể kết nối máy chủ AI lúc này: ${err.message}.</span>`;
        } finally {
            isGenerating = false;
            if (sendBtn) sendBtn.disabled = !isChatbotOnline || voiceState !== "idle";
            if (voiceBtn) voiceBtn.disabled = !isSpeechOnline || voiceState === "transcribing";
            if (typingIndicator) typingIndicator.style.display = "none";
            scrollToBottom();
            if (!isCompactViewport()) {
                chatInput?.focus();
            }
        }
    }

    // ---- Wiring ----
    loadHistory();
    initResizeHandle();
    initVoiceInput();

    toggleBtn.addEventListener("click", function () {
        if (!isChatOpen()) openChat();
        else closeChat();
    });

    closeBtn?.addEventListener("click", closeChat);
    btnQuickMenuToggle?.addEventListener("click", toggleQuickMenu);
    btnCloseDrawer?.addEventListener("click", closeQuickMenu);

    let wasActiveSession = false;
    try { wasActiveSession = sessionStorage.getItem(STORAGE_KEYS.active) === "true"; } catch { }
    if (wasActiveSession && !isCompactViewport()) {
        openChat();
    }

    window.visualViewport?.addEventListener("resize", () => syncPaneDimensions(true));
    window.visualViewport?.addEventListener("scroll", () => syncPaneDimensions(false));
    window.addEventListener("resize", () => syncPaneDimensions(true));

    resetBtn?.addEventListener("click", function () {
        cancelVoiceCapture();
        chatHistory = [];
        try { sessionStorage.removeItem(STORAGE_KEYS.history); } catch { }
        const botRows = messagesBox?.querySelectorAll(".msg-row") || [];
        for (let i = 1; i < botRows.length; i++) {
            botRows[i].remove();
        }
        closeQuickMenu();
    });

    messagesBox?.addEventListener("click", function (e) {
        const link = e.target.closest("a");
        if (!link) return;

        const href = link.getAttribute("href");
        if (!href) return;

        const jump = matchReaderJump(href, window.currentReadingBookId);
        if (jump.handled && typeof window.readerGoToPage === "function") {
            e.preventDefault();
            // Keep chat split-pane open on both desktop and mobile so user reads and chats side-by-side.
            window.readerGoToPage(jump.targetPage);
            try {
                const newUrl = new URL(window.location.href);
                newUrl.searchParams.set("page", jump.targetPage);
                window.history.replaceState({}, "", newUrl);
            } catch { }
        }
    });

    sendBtn?.addEventListener("click", () => handleSendMessage());
    chatInput?.addEventListener("input", autoResizeChatInput);
    chatInput?.addEventListener("keydown", function (e) {
        if (e.key === "Enter" && !e.shiftKey) {
            e.preventDefault();
            handleSendMessage();
        }
    });

    document.addEventListener("click", function (e) {
        const toggleTrigger = e.target.closest("[data-toggle-chat]");
        if (toggleTrigger) {
            e.preventDefault();
            if (!isChatOpen()) openChat();
            else closeChat();
            return;
        }
        const openTrigger = e.target.closest("[data-open-chat]");
        if (openTrigger) {
            e.preventDefault();
            openChat();
            return;
        }
        const btn = e.target.closest(".drawer-item-btn");
        if (btn) {
            const query = btn.getAttribute("data-query");
            if (query) {
                handleSendMessage(query);
            }
        }
    });

    document.addEventListener("visibilitychange", function () {
        if (!document.hidden && isChatOpen()) {
            syncChatbotStatus(true);
        }
    });
})();
