using System.Text.RegularExpressions;
using Finora.Domain.Entities;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Finora.Infrastructure.Services;

/// <summary>Regista o resultado de cada email. Nunca lança: um registo falhado não pode estragar o envio.</summary>
public sealed partial class EmailDeliveryLog(IServiceScopeFactory scopes, IHostEnvironment environment, ILogger<EmailDeliveryLog> logger)
{
    private const int KeepDays = 90;
    private const int MaxErrorLength = 300;

    public async Task RecordAsync(string kind, string? error)
    {
        // Em desenvolvimento a BD é a de produção: as falhas do PC apareceriam como falhas do site.
        if (environment.IsDevelopment()) return;
        try
        {
            // Scope próprio, para não gravar alterações pendentes de quem está a enviar o email.
            await using var scope = scopes.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
            var now = DateTime.UtcNow;
            db.EmailDeliveries.Add(new EmailDelivery { Id = Guid.NewGuid(), CreatedAt = now, Kind = kind, Error = error == null ? null : Clean(error) });
            await db.SaveChangesAsync();
            await db.EmailDeliveries.Where(e => e.CreatedAt < now.AddDays(-KeepDays)).ExecuteDeleteAsync();
        }
        catch (Exception ex)
        {
            logger.LogWarning(ex, "Não foi possível registar o resultado do email {Kind}.", kind);
        }
    }

    /// <summary>O Postmark repete o endereço do destinatário nas mensagens de erro: tira-se antes de guardar.</summary>
    public static string Clean(string error)
    {
        var text = EmailAddress().Replace(error, "[email]").ReplaceLineEndings(" ").Trim();
        return text.Length <= MaxErrorLength ? text : text[..MaxErrorLength];
    }

    [GeneratedRegex(@"[^\s@<>""',;:()]+@[^\s@<>""',;:()]+")]
    private static partial Regex EmailAddress();
}
