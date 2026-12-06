/**
 * Reactive Catalog Search & Filtering Controller
 * Instant AJAX narrowing without full page reloads, debounced typing,
 * AbortController race protection, and synchronized URL query state.
 */
(function (root) {
    'use strict';

    function normalizeText(value) {
        if (!value) return '';
        return String(value)
            .trim()
            .normalize('NFD')
            .replace(/[\u0300-\u036f]/g, '')
            .replace(/đ/g, 'd')
            .replace(/Đ/g, 'd')
            .replace(/\s+/g, ' ')
            .toLowerCase();
    }

    function buildCatalogQueryParams(state) {
        const params = new URLSearchParams();
        const search = (state.search || '').trim();
        if (search) params.set('search', search);

        (state.categoryIds || []).forEach(id => {
            const num = Number(id);
            if (num > 0) params.append('categoryIds', String(num));
        });

        (state.authorIds || []).forEach(id => {
            const num = Number(id);
            if (num > 0) params.append('authorIds', String(num));
        });

        if (state.fromYear) params.set('fromYear', String(state.fromYear));
        if (state.toYear) params.set('toYear', String(state.toYear));
        if (state.publisher) params.set('publisher', state.publisher);
        if (state.language) params.set('language', state.language);
        if (state.sortBy && state.sortBy !== 'relevance') params.set('sortBy', state.sortBy);
        if (state.page && Number(state.page) > 1) params.set('page', String(state.page));
        if (state.pageSize && Number(state.pageSize) !== 6) params.set('pageSize', String(state.pageSize));
        if (state.viewMode && state.viewMode !== 'grid') params.set('viewMode', state.viewMode);

        return params;
    }

    function shouldShowFacetItem(item, normalizedTerm, isExpanded) {
        const isChecked = !!item.checked;
        if (normalizedTerm) {
            return normalizeText(item.name).includes(normalizedTerm);
        }
        return !item.extra || isChecked || isExpanded;
    }

    if (typeof module !== 'undefined' && module.exports) {
        module.exports = { normalizeText, buildCatalogQueryParams, shouldShowFacetItem };
    }

    if (typeof document === 'undefined') return;

    document.addEventListener('DOMContentLoaded', function () {
        const form = document.getElementById('catalogSearchForm');
        const resultsRegion = document.getElementById('catalogResultsRegion');
        if (!form || !resultsRegion) return;

        const resultsUrl = form.getAttribute('data-results-url') || '/Books/Results';
        const indexUrl = form.getAttribute('action') || '/Books';

        const searchInput = document.getElementById('mainSearchInput');
        const clearBtn = document.getElementById('mainSearchClearBtn');
        const viewModeInput = document.getElementById('viewModeInput');
        const currentPageInput = document.getElementById('currentPageInput');
        const fromYearInput = document.getElementById('fromYearInput');
        const toYearInput = document.getElementById('toYearInput');
        const publisherSelect = document.getElementById('publisherSelect');
        const languageSelect = document.getElementById('languageSelect');
        const resetFiltersBtn = document.getElementById('resetFiltersBtn');
        const mobileFilterBadge = document.getElementById('mobileFilterCountBadge');
        const authorSearchInput = document.getElementById('authorSearchInput');

        let activeController = null;
        let searchDebounceTimer = null;
        let yearDebounceTimer = null;
        let categoryExpanded = false;
        let authorExpanded = false;

        function readFormState(pageOverride) {
            const categoryIds = Array.from(form.querySelectorAll('input[name="categoryIds"]:checked'))
                .map(cb => cb.value);
            const authorIds = Array.from(form.querySelectorAll('input[name="authorIds"]:checked'))
                .map(cb => cb.value);

            const sortBySelect = document.getElementById('sortBySelect');
            const pageSizeSelect = document.getElementById('pageSizeSelect');

            return {
                search: searchInput ? searchInput.value : '',
                categoryIds,
                authorIds,
                fromYear: fromYearInput ? fromYearInput.value.trim() : '',
                toYear: toYearInput ? toYearInput.value.trim() : '',
                publisher: publisherSelect ? publisherSelect.value : '',
                language: languageSelect ? languageSelect.value : '',
                sortBy: sortBySelect ? sortBySelect.value : 'relevance',
                page: pageOverride ?? (currentPageInput ? Number(currentPageInput.value || 1) : 1),
                pageSize: pageSizeSelect ? Number(pageSizeSelect.value || 6) : 6,
                viewMode: viewModeInput ? viewModeInput.value : 'grid'
            };
        }

        function syncFacetListVisibility(selector, normalizedTerm, isExpanded) {
            const items = form.querySelectorAll(selector);
            items.forEach(label => {
                const checkbox = label.querySelector('input[type="checkbox"]');
                const visible = shouldShowFacetItem({
                    name: label.getAttribute('data-name') || '',
                    extra: label.getAttribute('data-extra') === 'true',
                    checked: checkbox ? checkbox.checked : false
                }, normalizedTerm, isExpanded);
                label.classList.toggle('d-none', !visible);
            });
        }

        function updateFacetCounts(liveState) {
            if (!liveState) return;

            const catCounts = liveState.categoryCounts || {};
            form.querySelectorAll('input[data-facet-type="category"]').forEach(cb => {
                const id = cb.getAttribute('data-facet-id');
                const count = Number(catCounts[id] ?? 0);
                const badge = form.querySelector(`[data-count-for="category-${id}"]`);
                if (badge) badge.textContent = `(${count})`;
                const label = cb.closest('.filter-checkbox-item');
                if (label) label.classList.toggle('is-zero-count', count === 0 && !cb.checked);
            });

            const authCounts = liveState.authorCounts || {};
            form.querySelectorAll('input[data-facet-type="author"]').forEach(cb => {
                const id = cb.getAttribute('data-facet-id');
                const count = Number(authCounts[id] ?? 0);
                const badge = form.querySelector(`[data-count-for="author-${id}"]`);
                if (badge) badge.textContent = `(${count})`;
                const label = cb.closest('.filter-checkbox-item');
                if (label) label.classList.toggle('is-zero-count', count === 0 && !cb.checked);
            });

            const selectedCats = new Set((liveState.selectedCategoryIds || []).map(String));
            form.querySelectorAll('.trending-chip-item[data-category-id]').forEach(chip => {
                const catId = chip.getAttribute('data-category-id');
                chip.classList.toggle('active', selectedCats.has(String(catId)));
            });

            if (resetFiltersBtn) {
                resetFiltersBtn.classList.toggle('d-none', !liveState.hasActiveFilters);
            }

            if (mobileFilterBadge) {
                const count = Number(liveState.activeFilterCount || 0);
                mobileFilterBadge.textContent = String(count);
                mobileFilterBadge.classList.toggle('d-none', count <= 0);
            }

            const mobileDrawerCount = document.getElementById('mobileDrawerResultCount');
            if (mobileDrawerCount && liveState.totalItems != null) {
                mobileDrawerCount.textContent = String(liveState.totalItems);
            }

            if (currentPageInput && liveState.currentPage) {
                currentPageInput.value = String(liveState.currentPage);
            }
            if (viewModeInput && liveState.viewMode) {
                viewModeInput.value = liveState.viewMode;
            }

            syncFacetListVisibility('.category-list-item', '', categoryExpanded);
            syncFacetListVisibility('.author-list-item', normalizeText(authorSearchInput?.value), authorExpanded);
        }

        function setLoadingState(isLoading) {
            resultsRegion.setAttribute('aria-busy', isLoading ? 'true' : 'false');
            resultsRegion.classList.toggle('is-loading', isLoading);
            const indicator = document.getElementById('catalogLoadingIndicator');
            if (indicator) indicator.classList.toggle('d-none', !isLoading);
        }

        async function fetchResults(options) {
            const opts = options || {};
            const targetPage = opts.resetPage ? 1 : opts.page;
            if (opts.resetPage && currentPageInput) {
                currentPageInput.value = '1';
            }

            const state = readFormState(targetPage);
            const params = buildCatalogQueryParams(state);
            const queryString = params.toString();
            const fetchUrl = queryString ? `${resultsUrl}?${queryString}` : resultsUrl;
            const browserUrl = queryString ? `${indexUrl}?${queryString}` : indexUrl;

            if (activeController) {
                activeController.abort();
            }
            activeController = new AbortController();
            const controller = activeController;

            setLoadingState(true);

            try {
                const response = await fetch(fetchUrl, {
                    method: 'GET',
                    headers: { 'X-Requested-With': 'XMLHttpRequest' },
                    signal: controller.signal
                });

                if (!response.ok) {
                    throw new Error(`HTTP ${response.status}`);
                }

                const html = await response.text();
                if (controller.signal.aborted) return;

                resultsRegion.innerHTML = html;

                const stateEl = document.getElementById('catalogLiveState');
                if (stateEl && stateEl.textContent) {
                    try {
                        updateFacetCounts(JSON.parse(stateEl.textContent));
                    } catch (_) { }
                }

                window.history.replaceState({}, '', browserUrl);

                if (opts.scrollToTop) {
                    resultsRegion.scrollIntoView({ behavior: 'smooth', block: 'start' });
                }
            } catch (err) {
                if (err && err.name === 'AbortError') return;
                window.location.href = browserUrl;
            } finally {
                if (activeController === controller) {
                    setLoadingState(false);
                }
            }
        }

        function clearAllFilters() {
            if (searchInput) searchInput.value = '';
            if (clearBtn) clearBtn.classList.add('d-none');
            form.querySelectorAll('input[name="categoryIds"], input[name="authorIds"]').forEach(cb => {
                cb.checked = false;
            });
            if (fromYearInput) fromYearInput.value = '';
            if (toYearInput) toYearInput.value = '';
            if (publisherSelect) publisherSelect.value = '';
            if (languageSelect) languageSelect.value = '';
            if (authorSearchInput) authorSearchInput.value = '';
            fetchResults({ resetPage: true });
        }

        // Prevent full-page submit; execute reactive AJAX filtering instead
        form.addEventListener('submit', function (e) {
            e.preventDefault();
            clearTimeout(searchDebounceTimer);
            clearTimeout(yearDebounceTimer);
            fetchResults({ resetPage: true });
        });

        // Search input: debounced live filtering + clear button
        if (searchInput) {
            searchInput.addEventListener('input', function () {
                if (clearBtn) {
                    clearBtn.classList.toggle('d-none', this.value.trim().length === 0);
                }
                clearTimeout(searchDebounceTimer);
                searchDebounceTimer = setTimeout(() => {
                    fetchResults({ resetPage: true });
                }, 260);
            });
        }

        if (clearBtn && searchInput) {
            clearBtn.addEventListener('click', function () {
                searchInput.value = '';
                clearBtn.classList.add('d-none');
                searchInput.focus();
                clearTimeout(searchDebounceTimer);
                fetchResults({ resetPage: true });
            });
        }

        // Instant narrowing when checking/unchecking categories or authors
        form.querySelectorAll('input[name="categoryIds"], input[name="authorIds"]').forEach(cb => {
            cb.addEventListener('change', () => fetchResults({ resetPage: true }));
        });

        // Instant narrowing on Publisher & Language change
        publisherSelect?.addEventListener('change', () => fetchResults({ resetPage: true }));
        languageSelect?.addEventListener('change', () => fetchResults({ resetPage: true }));

        // Live debounced filtering for year inputs (ignore partial 1-3 digit typing)
        function isValidOrEmptyYear(raw) {
            if (!raw) return true;
            const num = Number(raw);
            return Number.isInteger(num) && num >= 1000 && num <= 2100;
        }
        function onYearInput() {
            clearTimeout(yearDebounceTimer);
            const fromVal = fromYearInput ? fromYearInput.value.trim() : '';
            const toVal = toYearInput ? toYearInput.value.trim() : '';
            if (!isValidOrEmptyYear(fromVal) || !isValidOrEmptyYear(toVal)) return;
            yearDebounceTimer = setTimeout(() => {
                fetchResults({ resetPage: true });
            }, 350);
        }
        fromYearInput?.addEventListener('input', onYearInput);
        toYearInput?.addEventListener('input', onYearInput);

        // Quick year preset pills
        form.querySelectorAll('.year-preset-btn').forEach(btn => {
            btn.addEventListener('click', function () {
                const from = this.getAttribute('data-from-year') || '';
                const to = this.getAttribute('data-to-year') || '';
                if (fromYearInput) fromYearInput.value = from;
                if (toYearInput) toYearInput.value = to;
                clearTimeout(yearDebounceTimer);
                fetchResults({ resetPage: true });
            });
        });

        // Trending category chips toggle the corresponding category filter
        form.querySelectorAll('.trending-chip-item[data-category-id]').forEach(chip => {
            chip.addEventListener('click', function (e) {
                e.preventDefault();
                const catId = this.getAttribute('data-category-id');
                const checkbox = form.querySelector(`input[name="categoryIds"][value="${catId}"]`);
                if (checkbox) {
                    checkbox.checked = !checkbox.checked;
                    fetchResults({ resetPage: true });
                }
            });
        });

        // Sidebar Reset button
        resetFiltersBtn?.addEventListener('click', clearAllFilters);

        // Author quick search (diacritic-insensitive, preserves expand/collapse state)
        authorSearchInput?.addEventListener('input', function () {
            const term = normalizeText(this.value);
            syncFacetListVisibility('.author-list-item', term, authorExpanded);
        });

        // Expand / Collapse toggles for long Category & Author lists
        const toggleCategoryBtn = document.getElementById('toggleCategoryBtn');
        toggleCategoryBtn?.addEventListener('click', function () {
            categoryExpanded = !categoryExpanded;
            syncFacetListVisibility('.category-list-item', '', categoryExpanded);
            this.innerHTML = categoryExpanded ? 'Thu gọn &uarr;' : 'Xem thêm &darr;';
        });

        const toggleAuthorBtn = document.getElementById('toggleAuthorBtn');
        toggleAuthorBtn?.addEventListener('click', function () {
            authorExpanded = !authorExpanded;
            syncFacetListVisibility('.author-list-item', normalizeText(authorSearchInput?.value), authorExpanded);
            this.innerHTML = authorExpanded ? 'Thu gọn &uarr;' : 'Xem thêm &darr;';
        });

        // Delegated handlers inside the dynamically swapped results region
        resultsRegion.addEventListener('change', function (e) {
            const target = e.target;
            if (!target) return;
            if (target.id === 'sortBySelect' || target.id === 'pageSizeSelect') {
                fetchResults({ resetPage: true });
            }
        });

        resultsRegion.addEventListener('click', function (e) {
            const gridBtn = e.target.closest('#btnGridView');
            if (gridBtn && viewModeInput && viewModeInput.value !== 'grid') {
                viewModeInput.value = 'grid';
                fetchResults();
                return;
            }

            const listBtn = e.target.closest('#btnListView');
            if (listBtn && viewModeInput && viewModeInput.value !== 'list') {
                viewModeInput.value = 'list';
                fetchResults();
                return;
            }

            const pageBtn = e.target.closest('button[data-page]');
            if (pageBtn) {
                e.preventDefault();
                if (pageBtn.disabled || pageBtn.closest('.disabled')) return;
                const page = Number(pageBtn.getAttribute('data-page'));
                if (page >= 1) {
                    if (currentPageInput) currentPageInput.value = String(page);
                    fetchResults({ page, scrollToTop: true });
                }
                return;
            }

            const clearChip = e.target.closest('[data-clear-filter]');
            if (clearChip) {
                e.preventDefault();
                const kind = clearChip.getAttribute('data-clear-filter');
                const val = clearChip.getAttribute('data-clear-value');

                if (kind === 'all') {
                    clearAllFilters();
                    return;
                }
                if (kind === 'search') {
                    if (searchInput) searchInput.value = '';
                    if (clearBtn) clearBtn.classList.add('d-none');
                } else if (kind === 'category' && val) {
                    const cb = form.querySelector(`input[name="categoryIds"][value="${val}"]`);
                    if (cb) cb.checked = false;
                } else if (kind === 'author' && val) {
                    const cb = form.querySelector(`input[name="authorIds"][value="${val}"]`);
                    if (cb) cb.checked = false;
                } else if (kind === 'year') {
                    if (fromYearInput) fromYearInput.value = '';
                    if (toYearInput) toYearInput.value = '';
                } else if (kind === 'publisher' && publisherSelect) {
                    publisherSelect.value = '';
                } else if (kind === 'language' && languageSelect) {
                    languageSelect.value = '';
                }

                fetchResults({ resetPage: true });
            }
        });
    });
})(typeof window !== 'undefined' ? window : globalThis);
