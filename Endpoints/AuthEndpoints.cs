using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.EntityFrameworkCore;
using SmartWaste.Data;
using SmartWaste.Services;

namespace SmartWaste.Endpoints;

public record LoginRequest(string Login, string Password);
public record PasswordRequest(string OldPassword, string NewPassword);

public static class AuthEndpoints
{
    public static void MapAuthEndpoints(this WebApplication app)
    {
        var g = app.MapGroup("/api/auth");

        g.MapPost("/login", async (LoginRequest req, HttpContext http, SmartWasteContext db) =>
        {
            if (string.IsNullOrWhiteSpace(req.Login) || string.IsNullOrEmpty(req.Password))
                return Results.BadRequest(new { error = "Вкажіть логін і пароль" });

            var login = req.Login.Trim();
            Models.User? user;
            try
            {
                user = await db.Users.Include(u => u.Role).AsNoTracking()
                    .FirstOrDefaultAsync(u => u.Login == login || u.Email == login);
            }
            catch (Exception ex)
            {
                var detail = http.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment()
                    ? $" ({ex.GetBaseException().Message})" : "";
                return Results.Json(new { error = "Немає зв'язку з базою даних" + detail }, statusCode: 500);
            }
            if (user is null || !user.IsActive || !PasswordHasher.Verify(req.Password, user.PasswordHash))
                return Results.Json(new { error = "Невірний логін або пароль" }, statusCode: 401);

            var claims = new List<Claim>
            {
                new(ClaimTypes.NameIdentifier, user.UserId.ToString()),
                new(ClaimTypes.Name, user.FullName),
                new(ClaimTypes.Email, user.Email),
                new(ClaimTypes.Role, user.Role.RoleName)
            };
            var identity = new ClaimsIdentity(claims, CookieAuthenticationDefaults.AuthenticationScheme);
            await http.SignInAsync(CookieAuthenticationDefaults.AuthenticationScheme, new ClaimsPrincipal(identity));
            return Results.Ok(new { user.UserId, user.FullName, user.Email, role = user.Role.RoleName });
        });

        g.MapPost("/logout", async (HttpContext http) =>
        {
            await http.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return Results.Ok();
        });

        g.MapPost("/password", async (PasswordRequest req, HttpContext http, SmartWasteContext db) =>
        {
            var user = await db.Users.FindAsync(int.Parse(http.User.FindFirstValue(ClaimTypes.NameIdentifier)!));
            if (user is null || !PasswordHasher.Verify(req.OldPassword ?? "", user.PasswordHash))
                return Results.BadRequest(new { error = "Поточний пароль неправильний" });
            if ((req.NewPassword ?? "").Length < 6) return Results.BadRequest(new { error = "Новий пароль: щонайменше 6 символів" });
            user.PasswordHash = PasswordHasher.Hash(req.NewPassword!);
            await db.SaveChangesAsync();
            return Results.Ok();
        }).RequireAuthorization(Policies.Staff);

        g.MapGet("/me", (HttpContext http) =>
        {
            var u = http.User;
            if (u.Identity?.IsAuthenticated != true) return Results.Ok(new { authenticated = false });
            return Results.Ok(new
            {
                authenticated = true,
                userId = int.Parse(u.FindFirstValue(ClaimTypes.NameIdentifier)!),
                fullName = u.FindFirstValue(ClaimTypes.Name),
                email = u.FindFirstValue(ClaimTypes.Email),
                role = u.FindFirstValue(ClaimTypes.Role)
            });
        });
    }
}
