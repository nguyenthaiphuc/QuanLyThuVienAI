(function () {
    const configEl = document.getElementById('adminChatbotConfig');
    const liveStatusUrl = configEl?.dataset.liveStatusUrl || '/Admin/Chatbot/GetLiveStatusJson';

    const liveCard = document.getElementById('liveJobProgressCard');
    const liveTitle = document.getElementById('liveJobTitle');
    const liveProgressBar = document.getElementById('liveJobProgressBar');
    const livePages = document.getElementById('liveJobPages');
    const liveChunks = document.getElementById('liveJobChunks');
    const liveIndicator = document.getElementById('liveSyncStatusIndicator');

    const statPending = document.getElementById('statPendingJobs');
    const statProcessing = document.getElementById('statProcessingJobs');
    const statFailed = document.getElementById('statFailedJobs');
    const statPublished = document.getElementById('statPublishedBooks');
    const statIndexed = document.getElementById('statIndexedBooks');

    const ollamaBadge = document.getElementById('ollamaStatusBadge');
    const ollamaErrorBox = document.getElementById('ollamaErrorBox');
    const ollamaErrorText = document.getElementById('ollamaErrorText');
    const qdrantBadge = document.getElementById('qdrantStatusBadge');
    const qdrantChunks = document.getElementById('qdrantChunksCount');
    const qdrantBooks = document.getElementById('qdrantBooksCount');
    const qdrantErrorBox = document.getElementById('qdrantErrorBox');
    const qdrantErrorText = document.getElementById('qdrantErrorText');

    const btnRefresh = document.getElementById('btnManualRefresh');
    const refreshSpinner = document.getElementById('refreshSpinner');
    const btnTestAi = document.getElementById('btnTestAiConnections');
    const testResultsBox = document.getElementById('aiConnectionTestResults');
    const testConnectionsUrl = configEl?.dataset.testConnectionsUrl || '/Admin/Chatbot/TestAiConnections';

    const killSwitchForm = document.getElementById('killSwitchForm');
    const switchEnabled = document.getElementById('switchEnabled');
    const switchEnabledLabel = document.getElementById('switchEnabledLabel');
    const killSwitchBadge = document.getElementById('killSwitchBadge');
    const killSwitchFeedback = document.getElementById('killSwitchFeedback');

    const tableBody = document.getElementById('indexingJobTableBody');

    const pollInterval = 2500;
    let pollCounter = 0;
    let isFetching = false;

    function escapeHtml(text) {
        if (!text) return '';
        return String(text)
            .replace(/&/g, '&amp;')
            .replace(/</g, '&lt;')
            .replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;');
    }

    function renderStatusBadge(status) {
        switch (status) {
            case 'COMPLETED':
                return '<span class="lib-badge badge-published">Hoàn tất</span>';
            case 'PROCESSING':
                return '<span class="lib-badge badge-pending">Đang xử lý</span>';
            case 'PENDING':
                return '<span class="lib-badge badge-draft">Đang chờ</span>';
            case 'FAILED':
                return '<span class="lib-badge badge-failed">Lỗi</span>';
            case 'CANCELLED':
                return '<span class="lib-badge badge-hidden">Đã hủy</span>';
            default:
                return `<span class="lib-badge badge-hidden">${escapeHtml(status)}</span>`;
        }
    }

    function renderRecentJobsTable(jobs) {
        if (!tableBody || !Array.isArray(jobs)) return;

        if (jobs.length === 0) {
            tableBody.innerHTML = '<tr><td colspan="10" class="text-center py-4 text-muted">Chưa có tác vụ lập chỉ mục nào trong hệ thống.</td></tr>';
            return;
        }

        const requestVerificationToken = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
        const currentPath = window.location.pathname;

        tableBody.innerHTML = jobs.map(job => {
            const pagesText = (job.totalPages && job.totalPages > 0)
                ? `${job.processedPages || 0}/${job.totalPages} trang`
                : '<span class="text-muted">-</span>';

            const chunksText = job.totalChunks != null ? job.totalChunks.toLocaleString() : '-';

            let detailHtml = '<span class="text-muted">-</span>';
            if (job.errorMessage) {
                detailHtml = `
                    <span class="text-danger d-inline-block text-truncate" style="max-width: 220px;" title="${escapeHtml(job.errorMessage)}">
                        <svg width="12" height="12" fill="currentColor" class="me-1 flex-shrink-0" viewBox="0 0 16 16">
                            <path d="M8.982 1.566a1.13 1.13 0 0 0-1.96 0L.165 13.233c-.457.778.091 1.767.98 1.767h13.713c.889 0 1.438-.99.98-1.767L8.982 1.566zM8 5c.535 0 .954.462.9.995l-.35 3.507a.552.552 0 0 1-1.1 0L7.1 5.995A.905.905 0 0 1 8 5zm.002 6a1 1 0 1 1 0 2 1 1 0 0 1 0-2z"/>
                        </svg>
                        ${escapeHtml(job.errorMessage)}
                    </span>`;
            } else if (job.status === 'COMPLETED') {
                detailHtml = '<span class="text-muted">Thành công</span>';
            }

            return `
                <tr id="jobRow-${job.jobId}">
                    <td class="fw-semibold">#${job.jobId}</td>
                    <td>
                        <a href="/Admin/Books/Edit/${job.bookId}" class="text-decoration-none fw-semibold">
                            ${escapeHtml(job.bookTitle)}
                        </a>
                    </td>
                    <td><span class="badge bg-light text-secondary border">${escapeHtml(job.jobType || 'FULLTEXT')}</span></td>
                    <td>${renderStatusBadge(job.status)}</td>
                    <td class="small">${pagesText}</td>
                    <td class="small">${chunksText}</td>
                    <td class="small">${job.retryCount}</td>
                    <td class="small">
                        <div>${escapeHtml(job.time || '')}</div>
                        <div class="text-muted" style="font-size: 0.75rem;">${escapeHtml(job.date || '')}</div>
                    </td>
                    <td class="small">${detailHtml}</td>
                    <td class="text-end text-nowrap">
                        <div class="d-inline-flex gap-1">
                            <form action="/Admin/Chatbot/SyncSingleBook" method="post" class="d-inline">
                                <input type="hidden" name="__RequestVerificationToken" value="${escapeHtml(requestVerificationToken)}">
                                <input type="hidden" name="bookId" value="${job.bookId}">
                                <input type="hidden" name="returnUrl" value="${escapeHtml(currentPath)}">
                                <button type="submit" class="btn btn-outline-primary btn-sm py-0 px-2" style="font-size: 0.78rem;" title="Đưa cuốn sách này vào hàng đợi lập chỉ mục lại">
                                    Index lại
                                </button>
                            </form>
                            <a href="/Admin/Books/Edit/${job.bookId}" class="btn btn-outline-secondary btn-sm py-0 px-2" style="font-size: 0.78rem;" title="Xem/sửa sách">
                                Sửa
                            </a>
                        </div>
                    </td>
                </tr>`;
        }).join('');
    }

    async function checkLiveStatus(forceHealth = false) {
        if (isFetching) return;
        isFetching = true;

        if (forceHealth && refreshSpinner) {
            refreshSpinner.classList.add('spinner-border', 'spinner-border-sm');
        }

        try {
            const query = forceHealth ? '?checkHealth=true' : '';
            const res = await fetch(liveStatusUrl + query, {
                headers: { 'Accept': 'application/json' },
                cache: 'no-store'
            });

            if (!res.ok) return;

            const data = await res.json();

            if (data.services) {
                const ollama = data.services.ollama;
                if (ollama && ollamaBadge) {
                    if (ollama.isOnline) {
                        ollamaBadge.className = 'lib-badge badge-published';
                        ollamaBadge.textContent = 'Đang chạy (Cục bộ)';
                        if (ollamaErrorBox) ollamaErrorBox.classList.add('d-none');
                    } else {
                        ollamaBadge.className = 'lib-badge badge-failed';
                        ollamaBadge.textContent = 'Chưa chạy';
                        if (ollamaErrorBox) {
                            ollamaErrorBox.classList.remove('d-none');
                            if (ollamaErrorText) {
                                ollamaErrorText.textContent = ollama.errorMessage || "Chưa khởi động dịch vụ Ollama (không thể kết nối cổng 11434). Vui lòng chạy lệnh 'ollama serve' trên máy chủ.";
                            }
                        }
                    }
                }

                const qdrant = data.services.qdrant;
                if (qdrant && qdrantBadge) {
                    if (qdrant.isHealthy) {
                        qdrantBadge.className = 'lib-badge badge-published';
                        qdrantBadge.textContent = `Online (${qdrant.latencyMs} ms)`;
                        if (qdrantErrorBox) qdrantErrorBox.classList.add('d-none');
                        if (qdrantChunks) qdrantChunks.textContent = (qdrant.chunksCount || 0).toLocaleString();
                        if (qdrantBooks) qdrantBooks.textContent = (qdrant.booksCount || 0).toLocaleString();
                    } else {
                        qdrantBadge.className = 'lib-badge badge-failed';
                        qdrantBadge.textContent = 'Gián đoạn';
                        if (qdrantErrorBox) {
                            qdrantErrorBox.classList.remove('d-none');
                            if (qdrantErrorText) qdrantErrorText.textContent = qdrant.errorMessage || 'Mất kết nối tới Qdrant Cloud.';
                        }
                    }
                }
            }

            const hasRunning = !!data.processingJob;
            const pending = data.pendingCount || 0;

            if (statPending) statPending.textContent = pending;
            if (statProcessing) statProcessing.textContent = data.processingJobsCount || (hasRunning ? '1' : '0');
            if (statFailed && data.failedJobsCount != null) statFailed.textContent = data.failedJobsCount;
            if (statPublished && data.publishedBooksCount != null) statPublished.textContent = data.publishedBooksCount;
            if (statIndexed && data.indexedBooksCount != null) statIndexed.textContent = data.indexedBooksCount;

            if (hasRunning) {
                if (liveCard) liveCard.classList.remove('d-none');
                if (liveIndicator) liveIndicator.classList.replace('d-none', 'd-inline-flex');

                const job = data.processingJob;
                if (liveTitle) {
                    liveTitle.textContent = 'Đang lập chỉ mục: #' + job.bookId + ' - ' + (job.bookTitle || 'Sách');
                }

                const processed = job.processedPages || 0;
                const total = job.totalPages || 0;
                const pct = total > 0 ? Math.min(100, Math.round((processed / total) * 100)) : 0;

                if (liveProgressBar) {
                    liveProgressBar.style.width = pct + '%';
                    liveProgressBar.setAttribute('aria-valuenow', pct);
                }

                if (livePages) {
                    livePages.textContent = total > 0
                        ? `Tiến độ: ${processed}/${total} trang (${pct}%)`
                        : 'Đang chuẩn bị trích xuất nội dung...';
                }

                if (liveChunks) {
                    liveChunks.textContent = `Vector chunks: ${(job.totalChunks || 0).toLocaleString()} chunks`;
                }
            } else {
                if (liveCard) liveCard.classList.add('d-none');
                if (liveIndicator) liveIndicator.classList.replace('d-inline-flex', 'd-none');
            }

            if (data.recentJobs && Array.isArray(data.recentJobs)) {
                renderRecentJobsTable(data.recentJobs);
            }
        } catch (err) {
            console.error('Lỗi khi lấy tiến trình Chatbot realtime:', err);
        } finally {
            isFetching = false;
            if (refreshSpinner) {
                refreshSpinner.classList.remove('spinner-border', 'spinner-border-sm');
            }
        }
    }

    if (killSwitchForm) {
        killSwitchForm.addEventListener('submit', async function (e) {
            e.preventDefault();
            const formData = new FormData(killSwitchForm);
            if (switchEnabled && !switchEnabled.checked) {
                formData.set('isEnabled', 'false');
            }

            try {
                const res = await fetch(killSwitchForm.action, {
                    method: 'POST',
                    headers: {
                        'Accept': 'application/json',
                        'X-Requested-With': 'XMLHttpRequest'
                    },
                    body: formData
                });

                const result = await res.json();
                if (result.success) {
                    const isEnabled = !!result.isEnabled;
                    if (killSwitchBadge) {
                        killSwitchBadge.className = isEnabled ? 'lib-badge badge-published' : 'lib-badge badge-draft';
                        killSwitchBadge.textContent = isEnabled ? 'Chatbot ĐANG BẬT' : 'Chatbot ĐANG TẮT';
                    }
                    if (switchEnabledLabel) {
                        switchEnabledLabel.textContent = isEnabled ? 'Cho phép bạn đọc chat' : 'Tạm dừng phục vụ';
                    }
                    if (killSwitchFeedback) {
                        killSwitchFeedback.className = isEnabled ? 'alert alert-success py-1 px-2 mt-2 mb-0 small' : 'alert alert-warning py-1 px-2 mt-2 mb-0 small';
                        killSwitchFeedback.textContent = result.message;
                        killSwitchFeedback.classList.remove('d-none');
                        setTimeout(() => killSwitchFeedback.classList.add('d-none'), 4000);
                    }
                }
            } catch (err) {
                console.error('Lỗi khi cập nhật Kill Switch:', err);
            }
        });

        if (switchEnabled) {
            switchEnabled.addEventListener('change', function () {
                if (switchEnabledLabel) {
                    switchEnabledLabel.textContent = this.checked ? 'Cho phép bạn đọc chat' : 'Tạm dừng phục vụ';
                }
            });
        }
    }

    if (btnRefresh) {
        btnRefresh.addEventListener('click', function () {
            checkLiveStatus(true);
        });
    }

    if (btnTestAi && testResultsBox) {
        btnTestAi.addEventListener('click', async function () {
            const antiForgeryToken = document.querySelector('input[name="__RequestVerificationToken"]')?.value || '';
            btnTestAi.disabled = true;
            const prevLabel = btnTestAi.textContent;
            btnTestAi.textContent = 'Đang kiểm tra...';
            testResultsBox.className = 'alert alert-light border small mb-3';
            testResultsBox.textContent = 'Đang đo độ trễ kết nối tới Gemini, Qdrant Cloud và Ollama...';

            try {
                const res = await fetch(testConnectionsUrl, {
                    method: 'POST',
                    headers: {
                        'Accept': 'application/json',
                        'X-Requested-With': 'XMLHttpRequest',
                        'RequestVerificationToken': antiForgeryToken
                    }
                });
                const data = await res.json();
                if (!res.ok || !data.success || !data.report) {
                    testResultsBox.className = 'alert alert-danger small mb-3';
                    testResultsBox.textContent = data.message || 'Không thể kiểm tra kết nối hạ tầng AI.';
                    return;
                }

                const items = [
                    { label: 'Google Gemini Chat', probe: data.report.gemini },
                    { label: 'Qdrant Vector Cloud', probe: data.report.qdrant },
                    { label: 'Ollama Embedding', probe: data.report.ollama }
                ];

                testResultsBox.className = 'row g-2 mb-3';
                testResultsBox.innerHTML = items.map(({ label, probe }) => `
                    <div class="col-md-4">
                        <div class="border rounded-2 p-2 small ${probe.isHealthy ? 'bg-success-subtle border-success-subtle' : 'bg-danger-subtle border-danger-subtle'}">
                            <div class="d-flex justify-content-between align-items-center fw-bold">
                                <span>${escapeHtml(label)}</span>
                                <span>${probe.isHealthy ? `OK (${probe.latencyMs} ms)` : `Lỗi (${probe.latencyMs} ms)`}</span>
                            </div>
                            <div class="text-muted text-truncate" title="${escapeHtml(probe.target)}">Mục tiêu: ${escapeHtml(probe.target)}</div>
                            <div class="mt-1">${escapeHtml(probe.message)}</div>
                        </div>
                    </div>`).join('');
            } catch (err) {
                console.error('Lỗi khi kiểm tra kết nối AI:', err);
                testResultsBox.className = 'alert alert-danger small mb-3';
                testResultsBox.textContent = 'Không thể gửi yêu cầu kiểm tra kết nối AI.';
            } finally {
                btnTestAi.disabled = false;
                btnTestAi.textContent = prevLabel;
            }
        });
    }

    document.addEventListener('visibilitychange', function () {
        if (!document.hidden) {
            checkLiveStatus(true);
        }
    });

    window.addEventListener('focus', function () {
        checkLiveStatus(true);
    });

    setInterval(() => {
        pollCounter++;
        checkLiveStatus(pollCounter % 4 === 0);
    }, pollInterval);

    checkLiveStatus(true);
})();
