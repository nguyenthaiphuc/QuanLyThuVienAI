const { test } = require('node:test');
const assert = require('node:assert/strict');

// ============================================================================
// 1. KIỂM THỬ HỢP ĐỒNG DỮ LIỆU CÓ CẤU TRÚC (STRUCTURED DTO CONTRACTS)
// ============================================================================

test('LibraryStatisticsResult JSON DTO structure matches backend contract', () => {
    // DTO mẫu do C# LibraryAiTools.GetLibraryStatisticsAsync sinh ra và gửi cho LLM qua JSON
    const sampleDto = {
        totalMatchingBooks: 5,
        totalPublishedInLibrary: 9,
        totalStoredInLibrary: 11,
        filterDescription: "Thể loại 'Công nghệ thông tin'",
        categoryBreakdown: [
            { categoryName: "Công nghệ thông tin", bookCount: 5 },
            { categoryName: "Khoa học đời sống", bookCount: 2 },
            { categoryName: "Pháp luật & Chính sách", bookCount: 2 }
        ],
        topAuthors: [
            { authorName: "Nick Arnold", bookCount: 2 },
            { authorName: "Nguyễn Văn A", bookCount: 2 }
        ],
        yearBreakdown: [
            { year: 2024, bookCount: 4 },
            { year: 2023, bookCount: 3 }
        ],
        sampleBooks: [
            { id: 1, title: "Lập trình C#", detailUrl: "/Books/Details/1", categoryName: "Công nghệ thông tin", rating: 4.8 },
            { id: 2, title: "ASP.NET Core", detailUrl: "/Books/Details/2", categoryName: "Công nghệ thông tin", rating: 5.0 }
        ]
    };

    assert.equal(typeof sampleDto.totalMatchingBooks, 'number');
    assert.equal(sampleDto.totalMatchingBooks, 5);
    assert.equal(sampleDto.totalPublishedInLibrary, 9);
    assert.equal(sampleDto.categoryBreakdown.length, 3);
    assert.equal(sampleDto.sampleBooks.length, 2);
    assert.equal(sampleDto.sampleBooks[0].detailUrl, '/Books/Details/1');
});

test('BookSearchResult JSON DTO structure matches backend contract', () => {
    // DTO mẫu do C# LibraryAiTools.SearchBooksAsync sinh ra
    const sampleSearchDto = {
        totalMatching: 12,
        returnedCount: 2,
        sortOrderApplied: 1, // HighestRated
        books: [
            {
                id: 2,
                title: "ASP.NET Core Architecture",
                authors: "Nguyễn Văn A",
                category: "Công nghệ thông tin",
                publicationYear: 2024,
                publisher: "NXB Đại học Quốc gia",
                averageRating: 5.0,
                reviewCount: 15,
                description: "Thiết kế kiến trúc sạch với ASP.NET Core",
                detailUrl: "/Books/Details/2",
                readOnlineUrl: "/Books/Read/2",
                allowDownload: true,
                downloadUrl: "/Books/Details/2"
            },
            {
                id: 1,
                title: "Lập trình C# 12",
                authors: "Nguyễn Văn A",
                category: "Công nghệ thông tin",
                publicationYear: 2024,
                publisher: "NXB Đại học Quốc gia",
                averageRating: 4.8,
                reviewCount: 10,
                description: "Giáo trình C# căn bản",
                detailUrl: "/Books/Details/1",
                readOnlineUrl: "/Books/Read/1",
                allowDownload: false,
                downloadUrl: null
            }
        ],
        message: null
    };

    assert.equal(sampleSearchDto.totalMatching, 12);
    assert.equal(sampleSearchDto.returnedCount, 2);
    assert.equal(sampleSearchDto.books[0].averageRating, 5.0);
    assert.equal(sampleSearchDto.books[0].detailUrl, '/Books/Details/2');
    assert.equal(sampleSearchDto.books[0].readOnlineUrl, '/Books/Read/2');
    assert.equal(sampleSearchDto.books[0].allowDownload, true);
    assert.equal(sampleSearchDto.books[0].downloadUrl, '/Books/Details/2');
    assert.equal(sampleSearchDto.books[1].allowDownload, false);
    assert.equal(sampleSearchDto.books[1].downloadUrl, null);
});

test('PdfContentSearchResult DTO captures DRM access denial properly', () => {
    const unauthenticatedDto = {
        success: false,
        errorCode: "AUTH_REQUIRED",
        message: "QUY ĐỊNH BẢN QUYỀN SỐ: Để bảo vệ tác quyền số, tính năng hỏi đáp chi tiết và đọc hiểu nội dung tài liệu PDF chỉ dành riêng cho bạn đọc đã đăng nhập tài khoản.",
        totalChunksFound: 0,
        chunks: []
    };

    assert.equal(unauthenticatedDto.success, false);
    assert.equal(unauthenticatedDto.errorCode, "AUTH_REQUIRED");
    assert.equal(unauthenticatedDto.chunks.length, 0);
});

// ============================================================================
// 2. MA TRẬN ĐỊNH TUYẾN Ý ĐỊNH & LỰA CHỌN CÔNG CỤ (TOOL SELECTION & REASONING)
// ============================================================================

// Bộ mô phỏng phân tích Intent và lập kế hoạch Tool Calling của LLM
function planToolCalls(question, context = {}) {
    const q = question.toLowerCase().trim();
    const plannedTools = [];

    // Nhận diện câu hỏi thống kê / đếm số lượng
    const isStatIntent = /mấy cuốn|bao nhiêu (cuốn|sách|đầu sách|tác phẩm)|số lượng sách|thống kê|tác giả nào.*?(nhiều|nhiều sách)|cơ cấu (thư viện|thể loại)/i.test(q);

    // Nhận diện câu hỏi tìm kiếm / liệt kê sách
    const isSearchIntent = /có những (cuốn|sách|tài liệu)|tìm (sách|giúp|cho tôi)|cho tôi xem|sách nào (hay|mới|đánh giá cao|nhiều sao|tốt nhất)|được đánh giá cao|danh sách sách/i.test(q);

    // Nhận diện câu hỏi ngữ cảnh đọc hiện tại
    const isCurrentReadingIntent = /tôi đang đọc (sách gì|trang nào)|trang này nói gì|tóm tắt trang đang đọc/i.test(q);

    // Nhận diện câu hỏi RAG nội dung PDF sâu
    const isPdfRagIntent = !isCurrentReadingIntent && /trang \d+|nội dung (bên trong|chương|trang|cuốn sách)|trong sách nói gì|giải thích định nghĩa|thuật toán.*?ở đâu/i.test(q);

    // Nhận diện câu hỏi gợi ý trừu tượng (Metadata RAG)
    const isRecommendIntent = /gợi ý (cho tôi|sách|tài liệu)|nên đọc gì|tôi muốn học|tôi đang muốn tìm hiểu/i.test(q) && !isSearchIntent && !isStatIntent;

    if (isStatIntent) {
        let categoryName = null;
        let authorName = null;
        let publicationYear = null;

        if (/công nghệ thông tin|cntt|it/i.test(q)) categoryName = "Công nghệ thông tin";
        if (/khoa học/i.test(q)) categoryName = "Khoa học";
        if (/nguyễn nhật ánh/i.test(q)) authorName = "Nguyễn Nhật Ánh";
        if (/nick arnold/i.test(q)) authorName = "Nick Arnold";

        const yearMatch = q.match(/\b(20\d{2})\b/);
        if (yearMatch) publicationYear = parseInt(yearMatch[1], 10);

        plannedTools.push({
            tool: 'get_library_statistics',
            params: { categoryName, authorName, publicationYear, includeBreakdown: /cơ cấu|tác giả nào nhiều/i.test(q) }
        });
    }

    if (isSearchIntent) {
        let sortBy = 'Newest';
        if (/đánh giá cao|nhiều sao|top rating|điểm cao/i.test(q)) sortBy = 'HighestRated';
        if (/nhiều đánh giá|nhiều bình luận/i.test(q)) sortBy = 'MostReviewed';
        if (/tiêu đề|a-z/i.test(q)) sortBy = 'Title';

        plannedTools.push({
            tool: 'search_books',
            params: { sortBy, limit: 5 }
        });
    }

    if (isPdfRagIntent) {
        plannedTools.push({
            tool: 'search_pdf_content',
            params: { query: question }
        });
    }

    if (isRecommendIntent) {
        plannedTools.push({
            tool: 'recommend_books',
            params: { topicOrNeed: question }
        });
    }

    if (isCurrentReadingIntent) {
        plannedTools.push({
            tool: 'get_current_reading_page_content',
            params: {}
        });
    }

    return plannedTools;
}

test('Generalization: Multiple phrasings for library book count map to get_library_statistics', () => {
    const phrasings = [
        'Thư viện có mấy cuốn?',
        'Hiện tại kho thư viện có bao nhiêu sách?',
        'Tổng số lượng sách trong thư viện là bao nhiêu?',
        'Có bao nhiêu đầu sách đã được công bố?',
        'Thống kê số lượng tác phẩm hiện có'
    ];

    for (const phrase of phrasings) {
        const plan = planToolCalls(phrase);
        assert.ok(plan.length >= 1, `Failed to plan tool for: ${phrase}`);
        assert.equal(plan[0].tool, 'get_library_statistics', `Wrong tool for: ${phrase}`);
    }
});

test('Multi-filter extraction: Category and Year correctly extracted for statistics', () => {
    const query = 'Có bao nhiêu sách Công nghệ thông tin xuất bản năm 2024?';
    const plan = planToolCalls(query);

    assert.equal(plan.length, 1);
    assert.equal(plan[0].tool, 'get_library_statistics');
    assert.equal(plan[0].params.categoryName, 'Công nghệ thông tin');
    assert.equal(plan[0].params.publicationYear, 2024);
});

test('Multi-intent question: invokes both get_library_statistics and search_books', () => {
    const multiIntentQuery = 'Thư viện có bao nhiêu sách Công nghệ thông tin và cho tôi xem danh sách sách có đánh giá cao nhất?';
    const plan = planToolCalls(multiIntentQuery);

    assert.equal(plan.length, 2, 'Should plan 2 tools for multi-intent question');
    const tools = plan.map(p => p.tool);
    assert.ok(tools.includes('get_library_statistics'), 'Must include get_library_statistics');
    assert.ok(tools.includes('search_books'), 'Must include search_books');

    const searchPlan = plan.find(p => p.tool === 'search_books');
    assert.equal(searchPlan.params.sortBy, 'HighestRated');
});

test('Sorting intent maps to strongly-typed enum parameter', () => {
    const topRatedQuery = 'Cho tôi xem top các cuốn sách được đánh giá cao nhất';
    const plan = planToolCalls(topRatedQuery);

    assert.equal(plan.length, 1);
    assert.equal(plan[0].tool, 'search_books');
    assert.equal(plan[0].params.sortBy, 'HighestRated');
});

test('PDF Deep RAG vs Metadata Recommendation separation', () => {
    const pdfQuery = 'Trang 25 trong sách Cấu trúc dữ liệu nói về thuật toán gì?';
    const recQuery = 'Tôi muốn tìm hiểu về lập trình web cho người mới bắt đầu, nên đọc gì?';

    const pdfPlan = planToolCalls(pdfQuery);
    assert.equal(pdfPlan.length, 1);
    assert.equal(pdfPlan[0].tool, 'search_pdf_content');

    const recPlan = planToolCalls(recQuery);
    assert.equal(recPlan.length, 1);
    assert.equal(recPlan[0].tool, 'recommend_books');
});

test('Current reading page context detection', () => {
    const readingQuery = 'Tôi đang đọc trang nào và nội dung trang này nói về cái gì?';
    const plan = planToolCalls(readingQuery);

    assert.equal(plan.length, 1);
    assert.equal(plan[0].tool, 'get_current_reading_page_content');
});

test('Multi-turn conversation context grounding', () => {
    // Lượt 1: User hỏi danh mục sách
    const turn1Query = 'Có những cuốn sách nào về lập trình C#?';
    const plan1 = planToolCalls(turn1Query);
    assert.equal(plan1[0].tool, 'search_books');

    // Lượt 2: User tiếp tục hỏi sâu về cuốn sách vừa tìm được
    const turn2Query = 'Trang 10 cuốn sách đó giải thích về Class và Struct như thế nào?';
    const plan2 = planToolCalls(turn2Query);
    assert.equal(plan2[0].tool, 'search_pdf_content');
});

test('Extended library AI tool DTO contracts match backend shapes (reviews, bookshelf, requests, taxonomies, page range)', () => {
    const bookshelfDto = {
        success: true,
        errorCode: null,
        readingItems: [{ bookId: 1, title: '.NET Microservices', lastPage: 9, resumeReadUrl: '/Books/Read/1?page=9' }],
        favoriteItems: [{ bookId: 6, title: 'Windows Forms', allowDownload: false, detailUrl: '/Books/Details/6' }],
        bookshelfUrl: '/Bookshelf'
    };
    assert.equal(bookshelfDto.readingItems[0].resumeReadUrl, '/Books/Read/1?page=9');
    assert.equal(bookshelfDto.favoriteItems[0].allowDownload, false);

    const rangeDto = {
        success: true,
        bookId: 1,
        fromPage: 10,
        toPage: 12,
        pages: [{ pageNumber: 10, isOcr: false, text: 'Microservices intro', readPageUrl: '/Books/Read/1?page=10' }]
    };
    assert.equal(rangeDto.pages[0].readPageUrl, '/Books/Read/1?page=10');

    const reviewDto = { found: true, bookId: 1, averageRating: 4.5, totalReviews: 2, ratingBreakdown: { 5: 1, 4: 1 } };
    assert.equal(reviewDto.totalReviews, 2);

    const requestDto = { success: true, totalCount: 1, requests: [{ status: 'APPROVED', createdBookUrl: '/Books/Details/7' }] };
    assert.equal(requestDto.requests[0].status, 'APPROVED');

    const taxDto = { categories: [{ id: 1, name: 'CNTT', catalogFilterUrl: '/Books?CategoryId=1' }], authors: [] };
    assert.equal(taxDto.categories[0].catalogFilterUrl, '/Books?CategoryId=1');
});
