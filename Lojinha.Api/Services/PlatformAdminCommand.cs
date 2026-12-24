using System.ComponentModel.DataAnnotations;
using System.Text;
using Lojinha.Api.Data;
using Lojinha.Api.Models;
using Microsoft.EntityFrameworkCore;

namespace Lojinha.Api.Services;

/// <summary>
/// Cria uma conta master ou, se o e-mail já existir, troca a senha dela e encerra suas sessões.
/// Uso: dotnet run -- criar-master voce@exemplo.com. A senha é pedida no terminal.
/// </summary>
public static class PlatformAdminCommand
{
    public const string Command = "criar-master";
    private const int MinPasswordLength = 12;
    private const int MaxPasswordLength = 128;

    /// <returns>Código de saída do processo.</returns>
    public static async Task<int> RunAsync(IServiceProvider services, string[] args)
    {
        if (args is not [Command, var typedEmail]
            || typedEmail.Length > 254
            || !new EmailAddressAttribute().IsValid(typedEmail))
        {
            Console.WriteLine($"Uso: dotnet run -- {Command} voce@exemplo.com");
            return 1;
        }

        var password = ReadPassword($"Senha ({MinPasswordLength} caracteres ou mais): ");
        if (password.Length is < MinPasswordLength or > MaxPasswordLength)
        {
            Console.WriteLine(
                $"A senha deve ter de {MinPasswordLength} a {MaxPasswordLength} caracteres.");
            return 1;
        }

        if (ReadPassword("Repita a senha: ") != password)
        {
            Console.WriteLine("As senhas não são iguais. Nada foi alterado.");
            return 1;
        }

        using var scope = services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        var email = PlatformAdminAuth.NormalizeEmail(typedEmail);
        var admin = await db.PlatformAdmins.SingleOrDefaultAsync(candidate => candidate.Email == email);
        var isNew = admin is null;
        if (admin is null)
        {
            admin = new PlatformAdmin
            {
                Id = Guid.NewGuid(),
                Email = email,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.PlatformAdmins.Add(admin);
        }

        admin.PasswordHash = PlatformAdminAuth.HashPassword(admin, password);
        admin.SecurityStamp = Guid.NewGuid();
        admin.AccessFailedCount = 0;
        admin.LockoutEnd = null;
        await db.SaveChangesAsync();
        Console.WriteLine(isNew
            ? $"Conta master criada para {email}."
            : $"Senha trocada e sessões encerradas para {email}.");
        return 0;
    }

    /// <summary>Lê sem exibir o que é digitado.</summary>
    private static string ReadPassword(string label)
    {
        Console.Write(label);
        if (Console.IsInputRedirected)
        {
            return Console.ReadLine() ?? string.Empty;
        }

        var password = new StringBuilder();
        while (Console.ReadKey(intercept: true) is { Key: not ConsoleKey.Enter } key)
        {
            if (key.Key == ConsoleKey.Backspace)
            {
                password.Length = Math.Max(0, password.Length - 1);
            }
            else if (!char.IsControl(key.KeyChar))
            {
                password.Append(key.KeyChar);
            }
        }

        Console.WriteLine();
        return password.ToString();
    }
}
