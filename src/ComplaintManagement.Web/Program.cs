using System.Text.Json.Serialization;
using System.Threading.RateLimiting;
using ComplaintManagement.Web;
using ComplaintManagement.Web.Data;
using ComplaintManagement.Web.Domain;
using ComplaintManagement.Web.Repositories;
using ComplaintManagement.Web.Services;
using ComplaintManagement.Web.Services.Qwen;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

var builder = WebApplication.CreateBuilder(args);
var config = builder.Configuration;

// ---------- Configuration ----------
// Secrets (connection string password, Qwen key) are expected from environment variables / user-secrets:
//   ConnectionStrings__ComplaintDb   and   Qwen__ApiKey
var connectionString = config.GetConnectionString("ComplaintDb");
if (string.IsNullOrWhiteSpace(connectionString) || connectionString.Contains("__SET_VIA_ENVIRONMENT__"))
    throw new InvalidOperationException("ConnectionStrings:ComplaintDb is not configured. Set the ConnectionStrings__ComplaintDb environment variable (see README).");
builder.Services.Configure<QwenOptions>(config.GetSection(QwenOptions.SectionName));

// ---------- MVC, security ----------
builder.Services.AddControllersWithViews(options =>
{
    options.Filters.Add(new AutoValidateAntiforgeryTokenAttribute());   // CSRF protection on every unsafe request
    options.Filters.Add<DomainExceptionFilter>();                       // BusinessRule/Forbidden -> friendly message
}).AddJsonOptions(o => o.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));

builder.Services.AddAntiforgery(o =>
{
    o.HeaderName = "RequestVerificationToken";   // used by fetch() calls from the dashboard scripts
    o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
});

builder.Services.AddAuthentication(Microsoft.AspNetCore.Authentication.Cookies.CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.LoginPath = "/Account/Login";
        o.AccessDeniedPath = "/Account/AccessDenied";
        o.ExpireTimeSpan = TimeSpan.FromHours(8);
        o.SlidingExpiration = true;
        o.Cookie.Name = "cms.auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Lax;
        o.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        // JSON API callers get a status code instead of an HTML redirect.
        o.Events.OnRedirectToLogin = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.StatusCode = StatusCodes.Status401Unauthorized;
            else ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
        o.Events.OnRedirectToAccessDenied = ctx =>
        {
            if (ctx.Request.Path.StartsWithSegments("/api")) ctx.Response.StatusCode = StatusCodes.Status403Forbidden;
            else ctx.Response.Redirect(ctx.RedirectUri);
            return Task.CompletedTask;
        };
    });

builder.Services.AddAuthorization(o =>
{
    // Secure by default: every endpoint requires a signed-in user unless it opts out with [AllowAnonymous].
    o.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build();
});

builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    var perMinute = config.GetValue("Security:PublicSubmissionsPerMinute", 5);
    // Throttle per client IP: anonymous complaint submission/tracking, and login attempts.
    o.AddPolicy("public", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = perMinute, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
    o.AddPolicy("login", ctx => RateLimitPartition.GetFixedWindowLimiter(ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 10, Window = TimeSpan.FromMinutes(1), QueueLimit = 0 }));
});

// ---------- Data access: stored procedures only ----------
builder.Services.AddSingleton<IStoredProcedureExecutor>(_ => new SqlStoredProcedureExecutor(connectionString));
builder.Services.AddScoped<IComplaintRepository, ComplaintRepository>();
builder.Services.AddScoped<ILookupRepository, LookupRepository>();
builder.Services.AddScoped<IUserRepository, UserRepository>();
builder.Services.AddScoped<IAiRepository, AiRepository>();
builder.Services.AddScoped<IAuditRepository, AuditRepository>();
builder.Services.AddScoped<IReportRepository, ReportRepository>();

// ---------- Services ----------
builder.Services.AddMemoryCache();
builder.Services.AddSingleton<IPasswordHasher, PasswordHasher>();
builder.Services.AddScoped<IAuthService, AuthService>();
builder.Services.AddScoped<IAuditService, AuditService>();
builder.Services.AddScoped<IUserService, UserService>();
builder.Services.AddScoped<ILookupService, LookupService>();
builder.Services.AddScoped<IWorkflowProvider, WorkflowProvider>();
builder.Services.AddScoped<IRoutingService, RoutingService>();
builder.Services.AddScoped<IComplaintService, ComplaintService>();
builder.Services.AddScoped<IAiService, AiService>();
builder.Services.AddScoped<IAiAdminService, AiAdminService>();
builder.Services.AddScoped<IReportService, ReportService>();
builder.Services.AddSingleton<IAiJobQueue, AiJobQueue>();
builder.Services.AddHostedService<AiJobWorker>();
// Typed HttpClient for the Qwen HTTP API. Timeouts/retries are handled inside QwenClient.
builder.Services.AddHttpClient<IQwenClient, QwenClient>(c => c.Timeout = Timeout.InfiniteTimeSpan);

var app = builder.Build();

if (!builder.Configuration.GetSection("Qwen").Get<QwenOptions>()!.IsConfigured)
    app.Logger.LogWarning("Qwen__ApiKey is not set: AI features are disabled until it is configured.");

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Home/Error");
    app.UseHsts();
    app.UseHttpsRedirection();
}

// Security headers. The UI uses no inline scripts or styles, so a strict CSP is possible.
app.Use(async (ctx, next) =>
{
    var h = ctx.Response.Headers;
    h["Content-Security-Policy"] = "default-src 'self'; img-src 'self' data:; style-src 'self'; script-src 'self'; frame-ancestors 'none'; base-uri 'self'; form-action 'self'";
    h["X-Content-Type-Options"] = "nosniff";
    h["X-Frame-Options"] = "DENY";
    h["Referrer-Policy"] = "strict-origin-when-cross-origin";
    h["Permissions-Policy"] = "camera=(), microphone=(), geolocation=()";
    await next();
});

app.UseStaticFiles();
app.UseRouting();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapGet("/health", () => Results.Ok(new { status = "ok" })).AllowAnonymous();
app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
app.Run();
