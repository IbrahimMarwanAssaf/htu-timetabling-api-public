using Microsoft.AspNetCore.Identity;
using Timetabling.Infrastructure.Identity;

namespace Timetabling.Api;

/// <summary>
/// Run mode <c>create-admin &lt;userName&gt;</c>: creates the first Scheduling Administrator account (FR-001, D-32).
/// Accounts are otherwise created by an administrator in the API, so this is how the first one appears.
/// The password comes from the environment variable <c>HTU_ADMIN_PASSWORD</c> or, when it is not set, from a hidden
/// prompt typed twice. It is never read from a file in the repository and never printed.
/// </summary>
public static class CreateAdminCommand
{
    public const string PasswordVariable = "HTU_ADMIN_PASSWORD";

    public static async Task<int> RunAsync(IServiceProvider services, string userName)
    {
        var password = Environment.GetEnvironmentVariable(PasswordVariable);
        if (string.IsNullOrEmpty(password))
        {
            if (Console.IsInputRedirected)
            {
                Console.Error.WriteLine($"Set {PasswordVariable} or run in a terminal to type the password.");
                return 2;
            }
            password = Prompt("Password: ");
            if (Prompt("Repeat password: ") != password)
            {
                Console.Error.WriteLine("The passwords differ. Nothing was created.");
                return 2;
            }
        }

        await using var scope = services.CreateAsyncScope();
        var users = scope.ServiceProvider.GetRequiredService<UserManager<AppUser>>();
        if (await users.FindByNameAsync(userName) is not null)
        {
            Console.Error.WriteLine($"An account named '{userName}' already exists. Nothing was created.");
            return 1;
        }

        var user = new AppUser { UserName = userName, CreatedAt = DateTimeOffset.UtcNow };
        var result = await users.CreateAsync(user, password);
        if (result.Succeeded) result = await users.AddToRoleAsync(user, AppRoles.Admin);
        if (!result.Succeeded)
        {
            foreach (var e in result.Errors) Console.Error.WriteLine(e.Description);
            if (user.Id is not null && await users.FindByIdAsync(user.Id) is { } partial) await users.DeleteAsync(partial);
            return 1;
        }

        Console.WriteLine($"Administrator account '{userName}' created.");
        return 0;
    }

    /// <summary>Reads a line without echoing it.</summary>
    private static string Prompt(string label)
    {
        Console.Write(label);
        var chars = new System.Text.StringBuilder();
        while (true)
        {
            var key = Console.ReadKey(intercept: true);
            if (key.Key == ConsoleKey.Enter) break;
            if (key.Key == ConsoleKey.Backspace) { if (chars.Length > 0) chars.Length--; }
            else if (!char.IsControl(key.KeyChar)) chars.Append(key.KeyChar);
        }
        Console.WriteLine();
        return chars.ToString();
    }
}
