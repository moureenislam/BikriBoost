using BikriBoost.Web.Models.Data;
using BikriBoost.Web.Models.Entities;
using BikriBoost.Web.Models.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Database: MariaDB through Pomelo, or SQLite for the local demo.
var cs = builder.Configuration.GetConnectionString("Default");
builder.Services.AddHttpContextAccessor();
builder.Services.AddScoped<ICurrentMerchant, HttpCurrentMerchant>();
// Demo:Hosted runs the same self-seeding SQLite demo on a public host, in Production mode
// (no developer error pages). Its data is rebuilt whenever the host restarts.
var hostedDemo = builder.Configuration.GetValue("Demo:Hosted", false);
var localDemo = (builder.Environment.IsDevelopment() || hostedDemo) && builder.Configuration["Database:Provider"] == "Sqlite";
if (hostedDemo && string.IsNullOrEmpty(builder.Configuration["FraudRegistry:HmacSecret"]))
{
    // No secret was configured on the host: use a random one for this run. Safe because the demo
    // database is recreated on every start, so no stored hash needs the old secret.
    builder.Configuration["FraudRegistry:HmacSecret"] = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
}
Directory.CreateDirectory(Path.Combine(builder.Environment.ContentRootPath, "App_Data"));
builder.Services.AddDbContext<AppDbContext>(o =>
{
    if (localDemo)
        o.UseSqlite($"Data Source={Path.Combine(builder.Environment.ContentRootPath, "App_Data", builder.Configuration["Demo:DatabaseFile"] ?? "marketing-demo.db")}");
    else
        o.UseMySql(cs ?? throw new InvalidOperationException("Connection string Default is missing."), new MariaDbServerVersion(new Version(10, 4, 32)));
});

// Identity: password hashing, lockout, and the four existing roles.
builder.Services
    .AddIdentity<AppUser, IdentityRole>(o =>
    {
        o.User.RequireUniqueEmail = true;
        o.Password.RequiredLength = 8;
        o.Lockout.MaxFailedAccessAttempts = 5;
        o.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
    })
    .AddEntityFrameworkStores<AppDbContext>()
    .AddDefaultTokenProviders()
    .AddClaimsPrincipalFactory<AppClaimsPrincipalFactory>();

builder.Services.ConfigureApplicationCookie(o => { o.LoginPath = "/Account/Login"; o.AccessDeniedPath = "/Account/AccessDenied"; });
builder.Services.AddScoped<DistrictDetector>();
builder.Services.AddScoped<OrderTextParser>();
builder.Services.AddScoped<OrderService>();
builder.Services.AddScoped<OrderLifecycleService>();
builder.Services.AddScoped<PaymentVerificationService>();
builder.Services.AddScoped<FraudRegistryService>();   // Feature 7
builder.Services.AddScoped<RiskScorer>();             // Feature 6
builder.Services.AddScoped<SettlementMatcher>();      // Feature 9
builder.Services.AddScoped<ProductService>();
builder.Services.AddScoped<AttendanceService>();
builder.Services.AddScoped<PayrollService>();
builder.Services.AddScoped<CommissionService>();
builder.Services.AddScoped<ReturnService>();
builder.Services.AddScoped<AuditService>();
builder.Services.AddScoped<ModeratorMetricsService>();
builder.Services.AddScoped<StaffService>();
builder.Services.AddScoped<MarketingUnitOfWork>();
builder.Services.AddScoped<ApprovalService>();
builder.Services.AddScoped<PostComposer>();
builder.Services.AddScoped<InboxService>();
builder.Services.AddScoped<TrackingService>();
builder.Services.AddScoped<InvoiceService>();
builder.Services.AddScoped<CourierRecommender>();
builder.Services.AddScoped<ReviewService>();
builder.Services.AddSingleton<ICoachModel, ClaudeCoachModel>();
builder.Services.AddScoped<CoachService>();
builder.Services.AddScoped<AssetService>();
builder.Services.AddScoped<CampaignService>();
builder.Services.AddScoped<RoiCalculator>();
builder.Services.AddScoped<FatigueDetector>();
builder.Services.AddSingleton<BrandComplianceChecker>();
builder.Services.AddScoped<SchedulingService>();
builder.Services.AddSingleton<IPublisher, SimulatedPublisher>();
builder.Services.AddHostedService<BikriBoost.Web.Jobs.MarketingWorker>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddControllersWithViews(o =>
{
    o.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());
    o.Filters.Add<MarketingErrors>();
    o.Filters.Add<MarketingInputValidation>();
});

var app = builder.Build();

if (app.Environment.IsDevelopment() || localDemo)
{
    if (localDemo)
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreatedAsync();
    }
    await DbSeeder.SeedAsync(app.Services);
    if (builder.Configuration.GetValue("Demo:SeedMarketing", localDemo))
    {
        await MarketingDemoSeeder.Seed(app.Services, app.Environment);
        await CommerceDemoSeeder.Seed(app.Services);
        await SalesDemoSeeder.Seed(app.Services, app.Environment);
    }
}
if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
}

app.UseHttpsRedirection();
app.UseRouting();

app.UseAuthentication();
app.UseActiveAccountCheck(); // Feature 15: switched-off accounts are signed out on every page
app.UseAuthorization();

app.MapStaticAssets();

app.MapControllerRoute(
    name: "default",
    pattern: "{controller=Home}/{action=Index}/{id?}")
    .WithStaticAssets();

app.Run();

public partial class Program
{
}
