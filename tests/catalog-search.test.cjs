const { test } = require('node:test');
const assert = require('node:assert/strict');
const {
    normalizeText,
    buildCatalogQueryParams,
    shouldShowFacetItem
} = require('../QuanLyThuVien/wwwroot/js/catalog-search.js');

test('normalizeText removes Vietnamese accents including d-stroke and normalizes whitespace', () => {
    assert.equal(normalizeText('  Lập Trình   Đồ Họa  '), 'lap trinh do hoa');
    assert.equal(normalizeText('Đặng Đức Huy'), 'dang duc huy');
    assert.equal(normalizeText(''), '');
    assert.equal(normalizeText(null), '');
});

test('buildCatalogQueryParams serializes active filters cleanly and omits defaults', () => {
    const defaultParams = buildCatalogQueryParams({
        search: '   ',
        categoryIds: [],
        authorIds: [],
        fromYear: '',
        toYear: '',
        publisher: '',
        language: '',
        sortBy: 'relevance',
        page: 1,
        pageSize: 6,
        viewMode: 'grid'
    });
    assert.equal(defaultParams.toString(), '');

    const filteredParams = buildCatalogQueryParams({
        search: 'ASP.NET Core',
        categoryIds: ['1', '3'],
        authorIds: ['2'],
        fromYear: '2020',
        toYear: '2024',
        publisher: 'NXB Trẻ',
        language: 'Tiếng Việt',
        sortBy: 'rating',
        page: 2,
        pageSize: 12,
        viewMode: 'list'
    });

    assert.equal(filteredParams.get('search'), 'ASP.NET Core');
    assert.deepEqual(filteredParams.getAll('categoryIds'), ['1', '3']);
    assert.deepEqual(filteredParams.getAll('authorIds'), ['2']);
    assert.equal(filteredParams.get('fromYear'), '2020');
    assert.equal(filteredParams.get('toYear'), '2024');
    assert.equal(filteredParams.get('publisher'), 'NXB Trẻ');
    assert.equal(filteredParams.get('language'), 'Tiếng Việt');
    assert.equal(filteredParams.get('sortBy'), 'rating');
    assert.equal(filteredParams.get('page'), '2');
    assert.equal(filteredParams.get('pageSize'), '12');
    assert.equal(filteredParams.get('viewMode'), 'list');
});

test('shouldShowFacetItem filters accent-insensitively and preserves collapse state when cleared', () => {
    const extraAuthor = { name: 'ThS. Nguyễn Đức Huy', extra: true, checked: false };
    const checkedExtra = { name: 'Steve Smith', extra: true, checked: true };
    const topAuthor = { name: 'Quốc Hội Việt Nam', extra: false, checked: false };

    // Collapsed & empty query: extra unchecked hidden, checked extra & top visible
    assert.equal(shouldShowFacetItem(extraAuthor, '', false), false);
    assert.equal(shouldShowFacetItem(checkedExtra, '', false), true);
    assert.equal(shouldShowFacetItem(topAuthor, '', false), true);

    // Searching "duc huy" reveals matching extra author immediately
    assert.equal(shouldShowFacetItem(extraAuthor, 'duc huy', false), true);
    assert.equal(shouldShowFacetItem(topAuthor, 'duc huy', false), false);

    // Clearing search restores collapsed visibility cleanly
    assert.equal(shouldShowFacetItem(extraAuthor, '', false), false);
    assert.equal(shouldShowFacetItem(extraAuthor, '', true), true);
});
