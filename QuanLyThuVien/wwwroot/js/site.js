/**
 * QuanLyThuVien - Client-side state synchronization & progressive enhancements
 */

(function () {
    // 1. Toast Notification Container
    function showToast(message, isError = false) {
        let toastContainer = document.getElementById('lib-toast-container');
        if (!toastContainer) {
            toastContainer = document.createElement('div');
            toastContainer.id = 'lib-toast-container';
            toastContainer.style.cssText = 'position: fixed; top: 72px; right: 20px; z-index: 1090; display: flex; flex-direction: column; gap: 8px; pointer-events: none; max-width: calc(100vw - 32px);';
            document.body.appendChild(toastContainer);
        }

        const toast = document.createElement('div');
        toast.className = `alert ${isError ? 'alert-danger' : 'alert-success'} shadow-sm py-2 px-3 mb-0 d-flex align-items-center gap-2`;
        toast.style.cssText = 'pointer-events: auto; min-width: 260px; max-width: 380px; font-size: 0.88rem; transition: opacity 0.3s ease, transform 0.3s ease; opacity: 0; transform: translateY(10px); border-radius: 8px;';

        const iconSvg = isError
            ? '<svg width="16" height="16" fill="currentColor" viewBox="0 0 16 16"><path d="M8 15A7 7 0 1 1 8 1a7 7 0 0 1 0 14zm0 1A8 8 0 1 0 8 0a8 8 0 0 0 0 16z"/><path d="M7.002 11a1 1 0 1 1 2 0 1 1 0 0 1-2 0zM7.1 4.995a.905.905 0 1 1 1.8 0l-.35 3.507a.552.552 0 0 1-1.1 0L7.1 4.995z"/></svg>'
            : '<svg width="16" height="16" fill="currentColor" viewBox="0 0 16 16"><path d="M16 8A8 8 0 1 1 0 8a8 8 0 0 1 16 0zm-3.97-3.03a.75.75 0 0 0-1.08.022L7.477 9.417 5.384 7.323a.75.75 0 0 0-1.06 1.06L6.97 11.03a.75.75 0 0 0 1.079-.02l3.992-4.99a.75.75 0 0 0-.01-1.05z"/></svg>';

        toast.innerHTML = `<span class="flex-shrink-0">${iconSvg}</span><span class="flex-grow-1">${message}</span>`;
        toastContainer.appendChild(toast);

        // Animate in
        requestAnimationFrame(() => {
            toast.style.opacity = '1';
            toast.style.transform = 'translateY(0)';
        });

        // Auto dismiss after 3 seconds
        setTimeout(() => {
            toast.style.opacity = '0';
            toast.style.transform = 'translateY(10px)';
            setTimeout(() => toast.remove(), 350);
        }, 3200);
    }

    window.libShowToast = showToast;

    // 2. Progressive Enhancement for Favorites Toggle (không reload trang khi lưu/bỏ yêu thích)
    document.addEventListener('submit', async function (e) {
        const form = e.target.closest('form');
        if (!form) return;

        const action = form.getAttribute('action') || '';
        if (!action.includes('Favorites/Toggle') && !action.includes('/Favorites/Toggle')) return;

        e.preventDefault();

        const submitBtn = form.querySelector('button[type="submit"]');
        if (submitBtn) submitBtn.disabled = true;

        try {
            const formData = new FormData(form);
            const res = await fetch(form.action, {
                method: 'POST',
                headers: {
                    'Accept': 'application/json',
                    'X-Requested-With': 'XMLHttpRequest'
                },
                body: formData
            });

            if (res.redirected) {
                window.location.href = res.url;
                return;
            }

            if (!res.ok) {
                const errData = await res.json().catch(() => null);
                showToast(errData?.message || 'Không thể cập nhật danh sách yêu thích lúc này.', true);
                if (submitBtn) submitBtn.disabled = false;
                return;
            }

            const data = await res.json();
            if (!data.success) {
                showToast(data.message || 'Không thể thực hiện thao tác.', true);
                if (submitBtn) submitBtn.disabled = false;
                return;
            }

            showToast(data.message || (data.isFavorite ? 'Đã lưu vào danh sách yêu thích.' : 'Đã xóa khỏi danh sách yêu thích.'));

            // Trường hợp 1: Người dùng đang ở trang danh sách yêu thích (/Favorites hoặc tab Yêu thích trong /Bookshelf)
            const favGrid = form.closest('#favorites-grid');
            const parentCol = form.closest('.col');

            if (favGrid && parentCol) {
                if (!data.isFavorite) {
                    parentCol.style.transition = 'all 0.3s ease';
                    parentCol.style.opacity = '0';
                    parentCol.style.transform = 'scale(0.95)';
                    setTimeout(() => {
                        parentCol.remove();
                        const remaining = favGrid.querySelectorAll('.col').length;
                        const countBadge = document.getElementById('shelf-fav-count');
                        if (countBadge) countBadge.textContent = String(remaining);

                        if (remaining === 0) {
                            const paneBody = document.getElementById('favorites-pane-body') || favGrid.parentElement;
                            paneBody.innerHTML = `
                                <div class="empty-state">
                                    <div class="empty-state-title">Danh sách yêu thích đang trống</div>
                                    <div class="empty-state-desc">Hãy duyệt qua kho sách và nhấn "Lưu vào yêu thích" để đánh dấu các tài liệu quan trọng.</div>
                                    <a href="/Books" class="btn btn-primary btn-sm">Khám phá kho sách</a>
                                </div>`;
                        }
                    }, 300);
                }
                return;
            }

            // Trường hợp 2: Nút ở trang Chi tiết sách (Details.cshtml) hoặc Card sách
            if (submitBtn) {
                if (data.isFavorite) {
                    submitBtn.classList.remove('btn-outline-primary');
                    submitBtn.classList.add('btn-outline-danger');
                    submitBtn.textContent = 'Đã lưu (Bỏ lưu)';
                    submitBtn.title = 'Bỏ khỏi danh sách yêu thích';
                } else {
                    submitBtn.classList.remove('btn-outline-danger');
                    submitBtn.classList.add('btn-outline-primary');
                    submitBtn.textContent = 'Lưu vào yêu thích';
                    submitBtn.title = 'Lưu vào danh sách yêu thích';
                }
                submitBtn.disabled = false;
            }
        } catch (err) {
            console.error('Lỗi khi cập nhật yêu thích:', err);
            showToast('Lỗi mạng khi cập nhật danh sách yêu thích.', true);
            if (submitBtn) submitBtn.disabled = false;
        }
    });
})();
