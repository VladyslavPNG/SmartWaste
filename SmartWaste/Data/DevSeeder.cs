using Microsoft.EntityFrameworkCore;
using SmartWaste.Services;

namespace SmartWaste.Data;

/// <summary>
/// У тестових даних SQL-скрипта паролі записані як заглушки ('hash_admin_001' тощо).
/// У режимі Development замінюємо такі заглушки справжнім PBKDF2-хешем демо-пароля,
/// щоб можна було увійти. У Production нічого не робить.
/// </summary>
public static class DevSeeder
{
    public static async Task RunAsync(WebApplication app)
    {
        var demoPassword = app.Configuration["Auth:ResetPlaceholderPasswordsTo"];
        if (!app.Environment.IsDevelopment() || string.IsNullOrWhiteSpace(demoPassword)) return;

        using var scope = app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<SmartWasteContext>();
        var log = scope.ServiceProvider.GetRequiredService<ILogger<SmartWasteContext>>();
        try
        {
            var users = await db.Users.Where(u => !u.PasswordHash.StartsWith("PBKDF2$")).ToListAsync();
            foreach (var u in users) u.PasswordHash = PasswordHasher.Hash(demoPassword);
            if (users.Count > 0)
            {
                await db.SaveChangesAsync();
                log.LogWarning("Демо-пароль встановлено для {Count} користувачів: {Emails}",
                    users.Count, string.Join(", ", users.Select(u => u.Email)));
            }
        }
        catch (Exception ex)
        {
            log.LogError(ex, "Не вдалося підключитися до SmartWasteDB. Перевірте рядок підключення та чи виконано SQL-скрипт.");
        }
    }
}
