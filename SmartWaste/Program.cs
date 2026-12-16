using System.Security.Claims;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using SmartWaste.Data;
using SmartWaste.Endpoints;
using SmartWaste.Models;
using SmartWaste.Services;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<SmartWasteContext>(o =>
    o.UseSqlServer(builder.Configuration.GetConnectionString("SmartWasteDB")));

builder.Services.Configure<RoutingOptions>(builder.Configuration.GetSection("Routing"));
builder.Services.AddScoped<TripService>();
builder.Services.AddHostedService<TripTicker>();

builder.Services.ConfigureHttpJsonOptions(o =>
{
    o.SerializerOptions.ReferenceHandler = ReferenceHandler.IgnoreCycles;
    o.SerializerOptions.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
    o.SerializerOptions.NumberHandling = System.Text.Json.Serialization.JsonNumberHandling.AllowReadingFromString;
});

// Автентифікація на cookie: для API повертаємо 401/403 замість редиректу.
builder.Services.AddAuthentication(CookieAuthenticationDefaults.AuthenticationScheme)
    .AddCookie(o =>
    {
        o.Cookie.Name = "SmartWaste.Auth";
        o.Cookie.HttpOnly = true;
        o.Cookie.SameSite = SameSiteMode.Strict;
        o.ExpireTimeSpan = TimeSpan.FromHours(10);
        o.SlidingExpiration = true;
        // Якщо адмін вимкнув акаунт або змінив роль — стара сесія припиняє діяти.
        o.Events.OnValidatePrincipal = async ctx =>
        {
            var db = ctx.HttpContext.RequestServices.GetRequiredService<SmartWasteContext>();
            if (!int.TryParse(ctx.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id)) { ctx.RejectPrincipal(); return; }
            var role = ctx.Principal!.FindFirstValue(ClaimTypes.Role);
            if (!await db.Users.AnyAsync(u => u.UserId == id && u.IsActive && u.Role.RoleName == role)) ctx.RejectPrincipal();
        };
        o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
        o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
    });

builder.Services.AddAuthorization(o =>
{
    // Усі користувачі в таблиці Users — працівники компанії.
    o.AddPolicy(Policies.Staff, p => p.RequireAuthenticatedUser());
    o.AddPolicy(Policies.Dispatch, p => p.RequireRole(RoleNames.Admin, RoleNames.Dispatcher));
    o.AddPolicy(Policies.Admin, p => p.RequireRole(RoleNames.Admin));
});

var app = builder.Build();

await DevSeeder.RunAsync(app);

// Демо: на старті застосунку датчики показують нові випадкові значення (щоб кожен запуск відрізнявся)
if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Simulation:Enabled")
    && app.Configuration.GetValue<bool>("Simulation:RandomizeOnStart"))
{
    try
    {
        using var scope = app.Services.CreateScope();
        await scope.ServiceProvider.GetRequiredService<TripService>().RandomizeBinsAsync();
    }
    catch (Exception ex) { app.Logger.LogWarning(ex, "Не вдалося згенерувати початкові показання"); }
}

// Будь-який збій в /api повертаємо як JSON; у Development — із першопричиною (внутрішнім винятком)
app.Use(async (ctx, next) =>
{
    try { await next(); }
    catch (Exception ex) when (ctx.Request.Path.StartsWithSegments("/api") && !ctx.Response.HasStarted)
    {
        app.Logger.LogError(ex, "Помилка в {Path}", ctx.Request.Path);
        ctx.Response.Clear();
        ctx.Response.StatusCode = 500;
        await ctx.Response.WriteAsJsonAsync(new
        {
            error = app.Environment.IsDevelopment() ? ex.GetBaseException().Message : "Внутрішня помилка сервера"
        });
    }
});

app.UseDefaultFiles();
app.UseStaticFiles();
app.UseAuthentication();
app.UseAuthorization();

// Ключ Google Maps для фронтенду (ключ браузерний — захищайте його обмеженням за адресою сайту в Google Cloud)
app.MapGet("/api/public/config", (IConfiguration cfg) =>
    Results.Ok(new { googleMapsKey = cfg["GoogleMaps:ApiKey"] ?? "" }));

// Діагностика: http://localhost:5080/api/health
app.MapGet("/api/health", async (SmartWasteContext db, IWebHostEnvironment env) =>
{
    try
    {
        var users = await db.Users.CountAsync();
        var placeholders = await db.Users.CountAsync(u => !u.PasswordHash.StartsWith("PBKDF2$"));
        return Results.Ok(new
        {
            database = "OK",
            environment = env.EnvironmentName,
            users,
            usersWithoutRealPassword = placeholders
        });
    }
    catch (Exception ex)
    {
        return Results.Json(new
        {
            database = "ПОМИЛКА",
            environment = env.EnvironmentName,
            error = ex.GetBaseException().Message
        }, statusCode: 500);
    }
});

app.MapPublicEndpoints();
app.MapAuthEndpoints();
app.MapStaffEndpoints();
app.MapAdminEndpoints();
app.MapIoTEndpoints();

app.Run();

public static class Policies
{
    public const string Staff = "Staff";
    public const string Dispatch = "Dispatch";
    public const string Admin = "Admin";
}
