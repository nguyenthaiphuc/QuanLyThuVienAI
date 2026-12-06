using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Controllers;
using Microsoft.AspNetCore.Mvc.Routing;
using Microsoft.AspNetCore.Mvc.ViewFeatures;
using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using QuanLyThuVien.Areas.Admin.Controllers;
using QuanLyThuVien.Controllers;
using QuanLyThuVien.Data;
using QuanLyThuVien.Models;
using QuanLyThuVien.Models.ViewModels;
using Xunit;

namespace QuanLyThuVien.Tests;

public class AccountAndAuthTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IServiceScope _scope;
    private readonly ApplicationDbContext _db;
    private readonly UserManager<ApplicationUser> _userManager;
    private readonly SignInManager<ApplicationUser> _signInManager;

    public AccountAndAuthTests()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDataProtection();
        services.AddControllersWithViews();
        services.AddDbContext<ApplicationDbContext>(opts =>
            opts.UseInMemoryDatabase($"AccountAuthTestDb_{Guid.NewGuid()}"));

        services.AddIdentity<ApplicationUser, IdentityRole>(options =>
        {
            options.Password.RequireDigit = true;
            options.Password.RequireLowercase = true;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequiredLength = 6;
            options.User.RequireUniqueEmail = true;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(5);
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.AllowedForNewUsers = true;
        })
        .AddEntityFrameworkStores<ApplicationDbContext>()
        .AddDefaultTokenProviders();

        services.AddSingleton<IHttpContextAccessor, HttpContextAccessor>();

        _provider = services.BuildServiceProvider();
        _scope = _provider.CreateScope();
        var sp = _scope.ServiceProvider;

        _db = sp.GetRequiredService<ApplicationDbContext>();
        _userManager = sp.GetRequiredService<UserManager<ApplicationUser>>();
        _signInManager = sp.GetRequiredService<SignInManager<ApplicationUser>>();
        var roleManager = sp.GetRequiredService<RoleManager<IdentityRole>>();

        foreach (var roleName in new[] { "Admin", "User" })
        {
            if (!roleManager.RoleExistsAsync(roleName).GetAwaiter().GetResult())
            {
                roleManager.CreateAsync(new IdentityRole(roleName)).GetAwaiter().GetResult();
            }
        }
    }

    public void Dispose()
    {
        _db.Database.EnsureDeleted();
        _scope.Dispose();
        _provider.Dispose();
    }

    private DefaultHttpContext BuildHttpContext(ClaimsPrincipal? principal = null)
    {
        var ctx = new DefaultHttpContext { RequestServices = _scope.ServiceProvider };
        if (principal != null)
        {
            ctx.User = principal;
        }
        var accessor = _scope.ServiceProvider.GetRequiredService<IHttpContextAccessor>();
        accessor.HttpContext = ctx;
        _signInManager.Context = ctx;
        return ctx;
    }

    private AccountController CreateAccountController(ClaimsPrincipal? principal = null)
    {
        var ctx = BuildHttpContext(principal);
        var actionCtx = new ActionContext(ctx, new RouteData(), new ControllerActionDescriptor());
        return new AccountController(_userManager, _signInManager, NullLogger<AccountController>.Instance)
        {
            ControllerContext = new ControllerContext(actionCtx),
            TempData = new TempDataDictionary(ctx, new StubTempDataProvider()),
            Url = new StubUrlHelper(actionCtx)
        };
    }

    private UsersController CreateUsersController(ClaimsPrincipal principal)
    {
        var ctx = BuildHttpContext(principal);
        var actionCtx = new ActionContext(ctx, new RouteData(), new ControllerActionDescriptor());
        return new UsersController(_userManager, _db, NullLogger<UsersController>.Instance)
        {
            ControllerContext = new ControllerContext(actionCtx),
            TempData = new TempDataDictionary(ctx, new StubTempDataProvider()),
            Url = new StubUrlHelper(actionCtx)
        };
    }

    [Fact]
    public async Task Register_CreatesActiveReaderUser_WithUserRoleOnly()
    {
        var ctrl = CreateAccountController();
        var vm = new RegisterViewModel
        {
            FullName = "Nguyễn Văn Độc Giả",
            Email = "reader01@thuvien.local",
            Password = "Password123",
            ConfirmPassword = "Password123"
        };

        var result = await ctrl.Register(vm);

        var redirect = Assert.IsType<RedirectToActionResult>(result);
        Assert.Equal("Index", redirect.ActionName);
        Assert.Equal("Home", redirect.ControllerName);

        var user = await _userManager.FindByEmailAsync("reader01@thuvien.local");
        Assert.NotNull(user);
        Assert.True(user!.IsActive);
        Assert.True(await _userManager.IsInRoleAsync(user, "User"));
        Assert.False(await _userManager.IsInRoleAsync(user, "Admin"));
    }

    [Fact]
    public async Task Register_RejectsDuplicateEmail_WithModelError()
    {
        var existing = new ApplicationUser
        {
            UserName = "dup@thuvien.local",
            Email = "dup@thuvien.local",
            FullName = "Existing User",
            IsActive = true
        };
        await _userManager.CreateAsync(existing, "Password123");

        var ctrl = CreateAccountController();
        var vm = new RegisterViewModel
        {
            FullName = "New User",
            Email = "dup@thuvien.local",
            Password = "Password123",
            ConfirmPassword = "Password123"
        };

        var result = await ctrl.Register(vm);

        var view = Assert.IsType<ViewResult>(result);
        Assert.False(ctrl.ModelState.IsValid);
        Assert.True(ctrl.ModelState.ContainsKey(nameof(vm.Email)));
    }

    [Fact]
    public async Task Login_RedirectsAdminToDashboard_AndReaderToHome()
    {
        var admin = new ApplicationUser { UserName = "adm@thuvien.local", Email = "adm@thuvien.local", FullName = "Admin", IsActive = true };
        var reader = new ApplicationUser { UserName = "usr@thuvien.local", Email = "usr@thuvien.local", FullName = "Reader", IsActive = true };
        await _userManager.CreateAsync(admin, "Admin123");
        await _userManager.AddToRoleAsync(admin, "Admin");
        await _userManager.CreateAsync(reader, "Reader123");
        await _userManager.AddToRoleAsync(reader, "User");

        var ctrlAdmin = CreateAccountController();
        var resAdmin = await ctrlAdmin.Login(new LoginViewModel { Email = "adm@thuvien.local", Password = "Admin123" });
        var rdAdmin = Assert.IsType<RedirectToActionResult>(resAdmin);
        Assert.Equal("Dashboard", rdAdmin.ControllerName);
        Assert.Equal("Admin", rdAdmin.RouteValues?["area"]);

        var ctrlReader = CreateAccountController();
        var resReader = await ctrlReader.Login(new LoginViewModel { Email = "usr@thuvien.local", Password = "Reader123" });
        var rdReader = Assert.IsType<RedirectToActionResult>(resReader);
        Assert.Equal("Home", rdReader.ControllerName);
    }

    [Fact]
    public async Task Login_BlocksInactiveUser_EvenWithCorrectPassword()
    {
        var locked = new ApplicationUser
        {
            UserName = "locked@thuvien.local",
            Email = "locked@thuvien.local",
            FullName = "Locked User",
            IsActive = false
        };
        await _userManager.CreateAsync(locked, "ValidPass123");

        var ctrl = CreateAccountController();
        var result = await ctrl.Login(new LoginViewModel { Email = "locked@thuvien.local", Password = "ValidPass123" });

        Assert.IsType<ViewResult>(result);
        Assert.False(ctrl.ModelState.IsValid);
        Assert.Contains(
            ctrl.ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage),
            m => m.Contains("đã bị khóa", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Login_LocksOutFor5Minutes_After5FailedAttempts()
    {
        var user = new ApplicationUser
        {
            UserName = "brute@thuvien.local",
            Email = "brute@thuvien.local",
            FullName = "Brute Target",
            IsActive = true
        };
        await _userManager.CreateAsync(user, "Correct123");

        var ctrl = CreateAccountController();
        IActionResult? fifthResult = null;
        for (int attempt = 1; attempt <= 5; attempt++)
        {
            ctrl.ModelState.Clear();
            fifthResult = await ctrl.Login(new LoginViewModel { Email = "brute@thuvien.local", Password = "Wrong999" });
        }

        Assert.IsType<ViewResult>(fifthResult);
        var reloaded = await _userManager.FindByEmailAsync("brute@thuvien.local");
        Assert.NotNull(reloaded);
        Assert.True(await _userManager.IsLockedOutAsync(reloaded!));
        Assert.NotNull(reloaded.LockoutEnd);
        Assert.InRange((reloaded.LockoutEnd!.Value - DateTimeOffset.UtcNow).TotalMinutes, 4.0, 5.5);

        // Even the correct password must be rejected while locked out
        ctrl.ModelState.Clear();
        await ctrl.Login(new LoginViewModel { Email = "brute@thuvien.local", Password = "Correct123" });
        Assert.Contains(
            ctrl.ModelState.Values.SelectMany(v => v.Errors).Select(e => e.ErrorMessage),
            m => m.Contains("tạm thời bị khóa", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task UsersToggleStatus_LocksUser_RotatesSecurityStamp_AndBlocksSelfLock()
    {
        var admin = new ApplicationUser { UserName = "admin1@thuvien.local", Email = "admin1@thuvien.local", FullName = "Admin 1", IsActive = true };
        var reader = new ApplicationUser { UserName = "reader2@thuvien.local", Email = "reader2@thuvien.local", FullName = "Reader 2", IsActive = true };
        await _userManager.CreateAsync(admin, "Admin123");
        await _userManager.CreateAsync(reader, "Reader123");
        var oldStamp = reader.SecurityStamp;

        var adminPrincipal = new ClaimsPrincipal(new ClaimsIdentity(
            new[] { new Claim(ClaimTypes.NameIdentifier, admin.Id), new Claim(ClaimTypes.Role, "Admin") },
            IdentityConstants.ApplicationScheme));
        var ctrl = CreateUsersController(adminPrincipal);

        // Self-lock must be prevented
        await ctrl.ToggleStatus(admin.Id);
        Assert.True((await _userManager.FindByIdAsync(admin.Id))!.IsActive);
        Assert.True(ctrl.TempData.ContainsKey("ErrorMessage"));

        // Locking another user must flip IsActive and rotate SecurityStamp
        ctrl.TempData.Clear();
        await ctrl.ToggleStatus(reader.Id);
        var updated = await _userManager.FindByIdAsync(reader.Id);
        Assert.False(updated!.IsActive);
        Assert.NotEqual(oldStamp, updated.SecurityStamp);
    }

    private sealed class StubTempDataProvider : ITempDataProvider
    {
        public IDictionary<string, object> LoadTempData(HttpContext context) => new Dictionary<string, object>();
        public void SaveTempData(HttpContext context, IDictionary<string, object> values) { }
    }

    private sealed class StubUrlHelper : IUrlHelper
    {
        public StubUrlHelper(ActionContext actionContext) => ActionContext = actionContext;
        public ActionContext ActionContext { get; }
        public string? Action(UrlActionContext actionContext) => $"/{actionContext.Controller}/{actionContext.Action}";
        public string? Content(string? contentPath) => contentPath;
        public bool IsLocalUrl(string? url) => !string.IsNullOrEmpty(url) && url.StartsWith('/') && !url.StartsWith("//");
        public string? Link(string? routeName, object? values) => "/";
        public string? RouteUrl(UrlRouteContext routeContext) => "/";
    }
}
