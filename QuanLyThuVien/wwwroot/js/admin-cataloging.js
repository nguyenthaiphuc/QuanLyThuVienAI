/**
 * QuanLyThuVien - Unified Admin Cataloging TagPicker & File Guards
 * Supports multi-select TagPickers with inline quick-add for Categories and Authors.
 */
(function (window) {
    'use strict';

    function removeAccents(str) {
        return (str || '')
            .normalize('NFD')
            .replace(/[\u0300-\u036f]/g, '')
            .toLowerCase()
            .trim();
    }

    function escapeHtml(text) {
        const div = document.createElement('div');
        div.textContent = text ?? '';
        return div.innerHTML;
    }

    const pickers = {};

    function initUnifiedTagPicker(config) {
        const {
            key,
            items,
            initialSelectedIds,
            hiddenSelect,
            searchInput,
            dropdown,
            chipsContainer,
            cardBox,
            quickAddInput,
            quickAddBtn,
            quickAddFeedback,
            quickAddUrl,
            token
        } = config;

        if (!hiddenSelect || !searchInput || !dropdown || !chipsContainer || !cardBox) {
            return null;
        }

        let allItems = Array.isArray(items) ? items.map(x => ({ id: Number(x.id), name: x.name })) : [];
        const selectedSet = new Set((initialSelectedIds || []).map(Number));

        function syncHiddenSelect() {
            hiddenSelect.innerHTML = '';
            selectedSet.forEach(id => {
                if (!allItems.some(x => x.id === id)) return;
                const opt = document.createElement('option');
                opt.value = id;
                opt.selected = true;
                hiddenSelect.appendChild(opt);
            });
        }

        function renderChips() {
            chipsContainer.innerHTML = '';
            let renderedCount = 0;
            selectedSet.forEach(id => {
                const item = allItems.find(x => x.id === id);
                if (!item) return;

                const chip = document.createElement('span');
                chip.className = 'tag-chip';
                chip.innerHTML = `<span>${escapeHtml(item.name)}</span><button type="button" class="tag-chip-remove" title="Xóa">&times;</button>`;
                chip.querySelector('.tag-chip-remove').addEventListener('click', (e) => {
                    e.stopPropagation();
                    removeTag(id);
                });
                chipsContainer.appendChild(chip);
                renderedCount++;
            });

            if (renderedCount === 0) {
                const hint = document.createElement('span');
                hint.className = 'tag-picker-empty-hint';
                hint.textContent = 'Chưa chọn mục nào — nhấp ô phía trên để chọn hoặc thêm nhanh.';
                chipsContainer.appendChild(hint);
            }
        }

        function addTag(id) {
            selectedSet.add(Number(id));
            syncHiddenSelect();
            renderChips();
            searchInput.value = '';
            hideDropdown();
            searchInput.focus();
        }

        function removeTag(id) {
            selectedSet.delete(Number(id));
            syncHiddenSelect();
            renderChips();
        }

        function renderDropdown(query = '') {
            const normalizedQuery = removeAccents(query);
            const unselected = allItems.filter(item => !selectedSet.has(item.id));
            const filtered = normalizedQuery
                ? unselected.filter(item => removeAccents(item.name).includes(normalizedQuery))
                : unselected;

            dropdown.innerHTML = '';
            if (filtered.length === 0) {
                dropdown.innerHTML = '<div class="tag-picker-dropdown-empty">Không tìm thấy kết quả</div>';
            } else {
                filtered.forEach(item => {
                    const itemDiv = document.createElement('div');
                    itemDiv.className = 'tag-picker-dropdown-item';
                    itemDiv.textContent = item.name;
                    itemDiv.addEventListener('mousedown', (e) => {
                        e.preventDefault();
                        addTag(item.id);
                    });
                    dropdown.appendChild(itemDiv);
                });
            }
            dropdown.style.display = 'block';
        }

        function hideDropdown() {
            dropdown.style.display = 'none';
        }

        cardBox.addEventListener('click', (e) => {
            if (!e.target.closest('.tag-chip-remove') && !e.target.closest('.tag-picker-dropdown')) {
                searchInput.focus();
            }
        });

        searchInput.addEventListener('focus', () => renderDropdown(searchInput.value));
        searchInput.addEventListener('input', () => renderDropdown(searchInput.value));
        searchInput.addEventListener('blur', () => setTimeout(hideDropdown, 180));
        searchInput.addEventListener('keydown', (e) => {
            if (e.key === 'Escape') {
                hideDropdown();
            } else if (e.key === 'Enter') {
                e.preventDefault();
                const firstOption = dropdown.querySelector('.tag-picker-dropdown-item');
                if (firstOption) {
                    firstOption.dispatchEvent(new MouseEvent('mousedown'));
                }
            }
        });

        if (quickAddBtn && quickAddInput && quickAddUrl) {
            function executeQuickAdd() {
                const name = quickAddInput.value.trim();
                if (!name) {
                    if (quickAddFeedback) {
                        quickAddFeedback.className = 'small text-danger mt-1';
                        quickAddFeedback.textContent = 'Vui lòng nhập tên.';
                    }
                    quickAddInput.focus();
                    return;
                }

                if (quickAddFeedback) {
                    quickAddFeedback.className = 'small text-muted mt-1';
                    quickAddFeedback.textContent = 'Đang xử lý...';
                }

                const formData = new FormData();
                formData.append('name', name);
                formData.append('reuseIfExists', 'true');
                if (token) formData.append('__RequestVerificationToken', token);

                fetch(quickAddUrl, {
                    method: 'POST',
                    headers: {
                        'Accept': 'application/json',
                        'X-Requested-With': 'XMLHttpRequest'
                    },
                    body: formData
                })
                    .then(r => r.json())
                    .then(res => {
                        if (res.success) {
                            upsertItem({ id: res.id, name: res.name });
                            addTag(res.id);
                            quickAddInput.value = '';
                            if (quickAddFeedback) {
                                quickAddFeedback.className = 'small text-success fw-semibold mt-1';
                                quickAddFeedback.textContent = `✓ ${res.message || `Đã chọn "${res.name}"`}`;
                            }
                        } else if (quickAddFeedback) {
                            quickAddFeedback.className = 'small text-danger mt-1';
                            quickAddFeedback.textContent = res.message || 'Không thể thêm.';
                        }
                    })
                    .catch(() => {
                        if (quickAddFeedback) {
                            quickAddFeedback.className = 'small text-danger mt-1';
                            quickAddFeedback.textContent = 'Lỗi kết nối khi lưu.';
                        }
                    });
            }

            quickAddBtn.addEventListener('click', executeQuickAdd);
            quickAddInput.addEventListener('keydown', (e) => {
                if (e.key === 'Enter') {
                    e.preventDefault();
                    executeQuickAdd();
                }
            });
        }

        function upsertItem(item) {
            const numId = Number(item.id);
            const existing = allItems.find(x => x.id === numId);
            if (existing) {
                existing.name = item.name;
            } else {
                allItems.push({ id: numId, name: item.name });
                allItems.sort((a, b) => a.name.localeCompare(b.name, 'vi'));
            }
            syncHiddenSelect();
            renderChips();
        }

        function removeItem(id) {
            const numId = Number(id);
            allItems = allItems.filter(x => x.id !== numId);
            selectedSet.delete(numId);
            syncHiddenSelect();
            renderChips();
        }

        syncHiddenSelect();
        renderChips();

        const api = { upsertItem, removeItem, addTag };
        if (key) {
            pickers[key] = api;
        }
        return api;
    }

    function notifyFileError(message) {
        if (typeof window.libShowToast === 'function') {
            window.libShowToast(message, true);
        } else {
            alert(message);
        }
    }

    function bindBookFileSizeGuards() {
        document.querySelector('input[name="PdfFile"]')?.addEventListener('change', function () {
            const file = this.files[0];
            if (file && file.size > 50 * 1024 * 1024) {
                notifyFileError(`Tệp "${file.name}" có dung lượng ${(file.size / 1024 / 1024).toFixed(1)} MB, vượt quá giới hạn cho phép (50 MB). Vui lòng chọn tệp nhỏ hơn.`);
                this.value = '';
            }
        });

        document.querySelector('input[name="CoverImage"]')?.addEventListener('change', function () {
            const file = this.files[0];
            if (file && file.size > 5 * 1024 * 1024) {
                notifyFileError(`Ảnh bìa "${file.name}" vượt quá giới hạn 5 MB. Vui lòng chọn ảnh nhỏ hơn.`);
                this.value = '';
            }
        });
    }

    function bindDefaultPicker(key, prefix, selectId, items, initialSelectedIds, quickAddUrl, token) {
        initUnifiedTagPicker({
            key,
            items,
            initialSelectedIds,
            hiddenSelect: document.getElementById(selectId),
            searchInput: document.getElementById(`${prefix}SearchInput`),
            dropdown: document.getElementById(`${prefix}Dropdown`),
            chipsContainer: document.getElementById(`${prefix}ChipsContainer`),
            cardBox: document.getElementById(`${prefix}PickerCard`),
            quickAddInput: document.getElementById(`${prefix}QuickInput`),
            quickAddBtn: document.getElementById(`${prefix}QuickAddBtn`),
            quickAddFeedback: document.getElementById(`${prefix}QuickFeedback`),
            quickAddUrl,
            token
        });
    }

    function initCatalogingWorkspace(config) {
        const token = config.token
            || document.querySelector('input[name="__RequestVerificationToken"]')?.value;

        if (config.categories) {
            bindDefaultPicker('categories', 'category', 'SelectedCategoryIds', config.categories, config.selectedCategoryIds || [], config.urls.saveCategory, token);
        }
        if (config.authors) {
            bindDefaultPicker('authors', 'author', 'SelectedAuthorIds', config.authors, config.selectedAuthorIds || [], config.urls.saveAuthor, token);
        }

        if (config.bindFileGuards) {
            bindBookFileSizeGuards();
        }
    }

    window.LibraryCataloging = {
        initUnifiedTagPicker,
        bindBookFileSizeGuards,
        initCatalogingWorkspace
    };
})(window);
