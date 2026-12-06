using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using QuanLyThuVien.Models;

namespace QuanLyThuVien.Data;

public static class DbInitializer
{
    public static async Task SeedAsync(IServiceProvider serviceProvider, IConfiguration configuration)
    {
        using var scope = serviceProvider.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
        var roleManager = scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>();
        var userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
        var logger = scope.ServiceProvider.GetService<ILoggerFactory>()?.CreateLogger("DbInitializer");

        // 1. Tự động áp dụng Migration (Đảm bảo CSDL được tạo đầy đủ bảng)
        await context.Database.MigrateAsync();

        // 2. Khởi tạo Roles mặc định
        string[] roles = ["Admin", "User"];
        foreach (var role in roles)
        {
            if (!await roleManager.RoleExistsAsync(role))
            {
                await roleManager.CreateAsync(new IdentityRole(role));
            }
        }

        // 3. Khởi tạo tài khoản Quản Trị Viên (chỉ tạo khi có mật khẩu cấu hình từ biến môi trường / appsettings.Development.json / User Secrets)
        var adminEmail = configuration["AdminAccount:Email"] ?? "admin@thuvien.local";
        var adminPassword = configuration["AdminAccount:Password"];

        var adminUser = await userManager.FindByEmailAsync(adminEmail);
        if (adminUser == null && !string.IsNullOrWhiteSpace(adminPassword))
        {
            adminUser = new ApplicationUser
            {
                UserName = adminEmail,
                Email = adminEmail,
                EmailConfirmed = true,
                FullName = "Quản Trị Viên",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };

            var result = await userManager.CreateAsync(adminUser, adminPassword);
            if (result.Succeeded)
            {
                await userManager.AddToRoleAsync(adminUser, "Admin");
            }
        }
        else if (adminUser == null)
        {
            logger?.LogWarning("Chưa thiết lập AdminAccount:Password trong cấu hình cục bộ; bỏ qua tạo tài khoản Admin mặc định.");
        }

        // 4. Khởi tạo tài khoản Bạn Đọc mẫu (chỉ tạo khi cấu hình DemoAccount:Password)
        var demoUserEmail = configuration["DemoAccount:Email"] ?? "user@thuvien.local";
        var demoUserPassword = configuration["DemoAccount:Password"];
        var demoUser = await userManager.FindByEmailAsync(demoUserEmail);
        if (demoUser == null && !string.IsNullOrWhiteSpace(demoUserPassword))
        {
            demoUser = new ApplicationUser
            {
                UserName = demoUserEmail,
                Email = demoUserEmail,
                EmailConfirmed = true,
                FullName = "Nguyễn Văn Độc Giả",
                IsActive = true,
                CreatedAt = DateTime.UtcNow
            };

            var result = await userManager.CreateAsync(demoUser, demoUserPassword);
            if (result.Succeeded)
            {
                await userManager.AddToRoleAsync(demoUser, "User");
            }
        }

        // 5. Khởi tạo danh mục thể loại sách chuẩn
        var defaultCategories = new List<(string Name, string Description)>
        {
            ("Công nghệ thông tin", "Sách về lập trình, phần mềm, mạng máy tính và Trí tuệ Nhân tạo"),
            ("Khoa học & Đời sống", "Sách khoa học tự nhiên, vật lý, hóa học và khám phá thế giới"),
            ("Kinh tế & Quản trị", "Tài liệu kinh doanh, khởi nghiệp, tài chính và quản trị học"),
            ("Văn học nghệ thuật", "Tiểu thuyết, truyện ngắn, thơ ca và tác phẩm kinh điển"),
            ("Kỹ năng sống", "Phát triển bản thân, tư duy phản biện và kỹ năng mềm"),
            ("Pháp luật & Chính sách", "Hệ thống văn bản quy phạm pháp luật, luật chuyên ngành và chính sách nhà nước"),
            ("Giáo dục & Đào tạo", "Tài liệu giáo dục, triết lý học tập và phương pháp giảng dạy")
        };

        foreach (var (name, desc) in defaultCategories)
        {
            if (!await context.Categories.AnyAsync(c => c.Name == name))
            {
                context.Categories.Add(new Category { Name = name, Description = desc });
            }
        }
        await context.SaveChangesAsync();

        // 6. Khởi tạo danh mục tác giả chuẩn (khớp với 7 tài liệu nguồn mở & văn bản pháp luật công khai trong Storage/books)
        var defaultAuthors = new List<(string Name, string? Biography)>
        {
            ("Cesar de la Torre", "Principal Program Manager trong nhóm phát triển .NET của Microsoft, tác giả chính tài liệu kiến trúc .NET Microservices."),
            ("Abel Wang", "Principal Cloud Advocate tại Microsoft chuyên về DevOps, CI/CD và Azure DevOps."),
            ("Quốc Hội Việt Nam", "Cơ quan đại biểu cao nhất của Nhân dân, cơ quan quyền lực nhà nước cao nhất của Nước CHXHCN Việt Nam."),
            ("Steve Smith", "Microsoft MVP, Software Architect và đồng tác giả tài liệu kiến trúc chính thức của Microsoft Developer Division."),
            ("Microsoft Corporation", "Tập đoàn công nghệ đa quốc gia phát triển nền tảng .NET, C# và điện toán đám mây Azure."),
            ("Scott Chacon", "Đồng sáng lập GitHub và đồng tác giả cuốn sách mở kinh điển Pro Git."),
            ("Ben Straub", "Kỹ sư phần mềm và đồng tác giả cuốn sách Pro Git (Phiên bản 2).")
        };

        foreach (var (name, bio) in defaultAuthors)
        {
            if (!await context.Authors.AnyAsync(a => a.Name == name))
            {
                context.Authors.Add(new Author { Name = name, Biography = bio });
            }
        }
        await context.SaveChangesAsync();

        // 7. Tự động seed bộ tài liệu mẫu công khai khi kiểm tra thấy tệp PDF thực tế tồn tại trong Storage/books
        if (!await context.Books.AnyAsync())
        {
            var fileStorage = scope.ServiceProvider.GetService<QuanLyThuVien.Services.Infrastructure.FileStorageService>();
            var categories = await context.Categories.ToDictionaryAsync(c => c.Name, c => c.Id);
            var authors = await context.Authors.ToDictionaryAsync(a => a.Name, a => a.Id);

            var sampleBooks = new List<(
                string Title,
                string? Description,
                string? Publisher,
                int? PublicationYear,
                string Language,
                string? CoverPath,
                string PdfPath,
                long PdfSize,
                bool AllowDownload,
                string RightsSource,
                string[] AuthorNames,
                string[] CategoryNames
            )>
            {
                (
                    ".NET Microservices: Architecture for Containerized .NET Applications",
                    "Tài liệu hướng dẫn kiến trúc hệ thống microservices trên nền tảng .NET, container Docker và giao tiếp phân tán từ Microsoft.",
                    "Microsoft Developer Division",
                    2024,
                    "Tiếng Anh",
                    null,
                    "books/NET-Microservices-Architecture-for-Containerized-NET-Applications.pdf",
                    12252888,
                    true,
                    "Tài liệu kỹ thuật mở chính thức của Microsoft Developer Division (giấy phép MIT / Open Documentation)",
                    ["Cesar de la Torre", "Microsoft Corporation"],
                    ["Công nghệ thông tin"]
                ),
                (
                    "DevOps for ASP.NET Core Developers",
                    "Hướng dẫn thực hành quy trình CI/CD, tự động hóa kiểm thử và triển khai ứng dụng web ASP.NET Core.",
                    "Microsoft Developer Division",
                    2023,
                    "Tiếng Anh",
                    null,
                    "books/DevOps-for-ASP.NET-Core-Developers.pdf",
                    2783896,
                    true,
                    "Tài liệu kỹ thuật mở chính thức của Microsoft Developer Division (giấy phép MIT / Open Documentation)",
                    ["Abel Wang", "Microsoft Corporation"],
                    ["Công nghệ thông tin"]
                ),
                (
                    "Bộ Luật Dân Sự (Luật số: 91/2015/QH13)",
                    "Bộ luật Dân sự số 91/2015/QH13 được Quốc hội khóa XIII thông qua, quy định địa vị pháp lý, chuẩn mực pháp lý về cách ứng xử của cá nhân, pháp nhân; quyền, nghĩa vụ về nhân thân và tài sản trong quan hệ dân sự.",
                    "Công báo Nước CHXHCN Việt Nam",
                    2015,
                    "Tiếng Việt",
                    null,
                    "books/6047-bo-luat-dan-su-thuviensach.vn.pdf",
                    1324726,
                    true,
                    "Văn bản quy phạm pháp luật nhà nước công khai phục vụ tra cứu toàn dân",
                    ["Quốc Hội Việt Nam"],
                    ["Pháp luật & Chính sách"]
                ),
                (
                    "Luật Đất Đai (Luật số: 31/2024/QH15)",
                    "Luật Đất đai số 31/2024/QH15 được Quốc hội khóa XV thông qua, quy định về chế độ sở hữu đất đai, quyền hạn và trách nhiệm của Nhà nước đại diện chủ sở hữu toàn dân về đất đai và thống nhất quản lý về đất đai.",
                    "Công báo Nước CHXHCN Việt Nam",
                    2024,
                    "Tiếng Việt",
                    null,
                    "books/6052-luat-dat-dai-thuviensach.vn.pdf",
                    2118654,
                    true,
                    "Văn bản quy phạm pháp luật nhà nước công khai phục vụ tra cứu toàn dân",
                    ["Quốc Hội Việt Nam"],
                    ["Pháp luật & Chính sách"]
                ),
                (
                    "Architecting Modern Web Applications with ASP.NET Core and Azure",
                    "Cẩm nang hướng dẫn kiến trúc ứng dụng web hiện đại (Clean Architecture, DDD, Monoliths, Microservices và Container hóa) sử dụng ASP.NET Core và nền tảng đám mây Microsoft Azure.",
                    "Microsoft Developer Division",
                    2023,
                    "Tiếng Anh",
                    null,
                    "books/Architecting-Modern-Web-Applications-with-ASP.NET-Core-and-Azure.pdf",
                    3173556,
                    true,
                    "Tài liệu kỹ thuật mở chính thức của Microsoft Developer Division",
                    ["Steve Smith", "Microsoft Corporation"],
                    ["Công nghệ thông tin"]
                ),
                (
                    "Pro Git (Phiên bản 2)",
                    "Sách hướng dẫn toàn diện về hệ thống quản lý phiên bản Git từ cơ bản đến nâng cao, phát hành theo giấy phép mở.",
                    "Apress / Git Community",
                    2024,
                    "Tiếng Anh",
                    null,
                    "books/progit.pdf",
                    18803458,
                    true,
                    "Tài liệu mã nguồn mở phát hành theo giấy phép Creative Commons CC BY-NC-SA 3.0 (git-scm.com/book)",
                    ["Scott Chacon", "Ben Straub"],
                    ["Công nghệ thông tin"]
                ),
                (
                    "Luật An Toàn Thông Tin Mạng (Luật số: 86/2015/QH13 – Bản quét)",
                    "Văn bản Luật An toàn thông tin mạng nước CHXHCN Việt Nam (bản quét ký số chính thức từ Cổng Thông tin điện tử Chính phủ).",
                    "Cổng Thông tin điện tử Chính phủ",
                    2015,
                    "Tiếng Việt",
                    null,
                    "books/luat-an-toan-thong-tin-mang-86-2015-qh13.pdf",
                    2081205,
                    true,
                    "Văn bản quy phạm pháp luật công khai từ Cổng TTĐT Chính phủ (datafiles.chinhphu.vn – Điều 15 Luật SHTT)",
                    ["Quốc Hội Việt Nam"],
                    ["Công nghệ thông tin", "Pháp luật & Chính sách"]
                )
            };

            foreach (var item in sampleBooks)
            {
                if (fileStorage != null)
                {
                    var pdfFullPath = fileStorage.GetSafeStorageFullPath(item.PdfPath);
                    if (pdfFullPath == null || !File.Exists(pdfFullPath))
                    {
                        logger?.LogWarning("Bỏ qua seed sách '{Title}' vì không tìm thấy tệp PDF tại '{PdfPath}'.", item.Title, item.PdfPath);
                        continue;
                    }
                }

                var book = new Book
                {
                    Title = item.Title,
                    Description = item.Description,
                    Publisher = item.Publisher,
                    PublicationYear = item.PublicationYear,
                    Language = item.Language,
                    CoverPath = item.CoverPath,
                    PdfPath = item.PdfPath,
                    PdfSize = item.PdfSize,
                    AllowDownload = item.AllowDownload,
                    Status = BookStatus.Published,
                    RightsSource = item.RightsSource,
                    RightsConfirmedAt = DateTime.UtcNow,
                    CreatedAt = DateTime.UtcNow,
                    UploadedById = adminUser?.Id
                };

                foreach (var authorName in item.AuthorNames)
                {
                    if (authors.TryGetValue(authorName, out var authorId))
                    {
                        book.BookAuthors.Add(new BookAuthor { AuthorId = authorId });
                    }
                }

                foreach (var catName in item.CategoryNames)
                {
                    if (categories.TryGetValue(catName, out var catId))
                    {
                        book.BookCategories.Add(new BookCategory { CategoryId = catId });
                    }
                }

                context.Books.Add(book);
            }

            await context.SaveChangesAsync();
        }
    }
}
