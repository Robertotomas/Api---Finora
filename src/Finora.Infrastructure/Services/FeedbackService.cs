using System.Linq.Expressions;
using Finora.Application.DTOs.Feedback;
using Finora.Application.Interfaces;
using Finora.Application.Options;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Finora.Infrastructure.Services;

public class FeedbackService(
    ApplicationDbContext db,
    ISubscriptionService subscriptions,
    IBackgroundTaskQueue backgroundTasks,
    IServiceProvider services,
    IOptions<AdminOptions> adminOptions,
    IOptions<AppOptions> appOptions,
    ILogger<FeedbackService> logger) : IFeedbackService
{
    public const int MaxPerDay = 20;
    private const int PageSize = 25;

    private string BaseUrl => appOptions.Value.PublicBaseUrl.TrimEnd('/');

    public async Task<(FeedbackDto Ticket, bool ScreenshotSaved)?> CreateAsync(Guid userId, CreateFeedback request, CancellationToken ct = default)
    {
        var since = DateTime.UtcNow.AddDays(-1);
        if (await db.FeedbackTickets.CountAsync(t => t.UserId == userId && t.CreatedAt > since, ct) >= MaxPerDay)
            return null;

        var householdId = await db.Users.Where(u => u.Id == userId).Select(u => u.HouseholdId).FirstOrDefaultAsync(ct);
        var plan = householdId is { } h ? await subscriptions.GetActivePlanAsync(h, ct) : null;

        var ticket = new FeedbackTicket
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Type = request.Type,
            Message = request.Message,
            Page = request.Page,
            Plan = (plan ?? SubscriptionPlan.Free).ToString(),
            Browser = request.Browser,
            Language = request.Language,
            CreatedAt = DateTime.UtcNow
        };
        ticket.ScreenshotPath = await TryUploadAsync(ticket.Id, request.Screenshot, ct);

        db.FeedbackTickets.Add(ticket);
        await db.SaveChangesAsync(ct);

        var to = adminOptions.Value.NotifyEmail;
        if (to.Length == 0)
            logger.LogWarning("Pedido de feedback guardado sem aviso por email: Admin:Email não está configurado.");
        else
            QueueEmail("aviso de feedback novo", (email, token) => email.SendFeedbackReceivedAsync(
                to, TypeName(ticket.Type), ticket.Message, ticket.Page, ticket.Plan, $"{BaseUrl}/admin?ticket={ticket.Id}", token));

        return (ToDto(ticket), request.Screenshot == null || ticket.ScreenshotPath != null);
    }

    public async Task<IReadOnlyList<FeedbackDto>> GetMineAsync(Guid userId, CancellationToken ct = default)
    {
        var tickets = await db.FeedbackTickets.AsNoTracking()
            .Where(t => t.UserId == userId)
            .OrderByDescending(t => t.CreatedAt)
            .Take(50)
            .ToListAsync(ct);
        return tickets.Select(ToDto).ToList();
    }

    public async Task<AdminFeedbackPage> ListAsync(FeedbackStatus? status, FeedbackType? type, int page, CancellationToken ct = default)
    {
        var ofType = db.FeedbackTickets.AsNoTracking().Where(t => type == null || t.Type == type);
        var counts = await ofType.GroupBy(t => t.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct);

        var filtered = ofType.Where(t => status == null || t.Status == status);
        var items = await filtered
            .OrderByDescending(t => t.CreatedAt)
            .Skip((Math.Clamp(page, 1, 10_000) - 1) * PageSize)
            .Take(PageSize)
            .Select(ToAdminDto)
            .ToListAsync(ct);
        return new AdminFeedbackPage(items, await filtered.CountAsync(ct), counts.ToDictionary(c => (int)c.Key, c => c.Count));
    }

    public Task<AdminFeedbackDto?> GetAsync(Guid id, CancellationToken ct = default) =>
        db.FeedbackTickets.AsNoTracking().Where(t => t.Id == id).Select(ToAdminDto).FirstOrDefaultAsync(ct);

    public async Task<byte[]?> GetScreenshotAsync(Guid id, CancellationToken ct = default)
    {
        var path = await db.FeedbackTickets.Where(t => t.Id == id).Select(t => t.ScreenshotPath).FirstOrDefaultAsync(ct);
        return path == null ? null : await services.GetRequiredService<IFileStorageService>().DownloadAsync(path, ct);
    }

    public async Task<bool> SetStatusAsync(Guid id, FeedbackStatus status, CancellationToken ct = default) =>
        await db.FeedbackTickets.Where(t => t.Id == id && t.Reply == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Status, status)
                .SetProperty(t => t.UpdatedAt, DateTime.UtcNow), ct) > 0;

    public async Task<ReplyResult> ReplyAsync(Guid id, string reply, CancellationToken ct = default)
    {
        var now = DateTime.UtcNow;
        await using var tx = await db.Database.BeginTransactionAsync(ct);

        // A condição "ainda sem resposta" vai no próprio UPDATE: dois cliques seguidos nunca enviam duas respostas.
        var updated = await db.FeedbackTickets.Where(t => t.Id == id && t.Reply == null)
            .ExecuteUpdateAsync(s => s
                .SetProperty(t => t.Reply, reply)
                .SetProperty(t => t.RepliedAt, now)
                .SetProperty(t => t.UpdatedAt, now)
                .SetProperty(t => t.Status, FeedbackStatus.Closed), ct);
        if (updated == 0)
            return await db.FeedbackTickets.AnyAsync(t => t.Id == id, ct) ? ReplyResult.AlreadyReplied : ReplyResult.NotFound;

        var ticket = await db.FeedbackTickets.AsNoTracking().Include(t => t.User).FirstAsync(t => t.Id == id, ct);
        if (ticket.User!.HouseholdId is { } householdId)
        {
            db.Notifications.Add(new Notification
            {
                Id = Guid.NewGuid(),
                HouseholdId = householdId,
                UserId = ticket.UserId, // só para quem enviou, não para o parceiro
                Type = NotificationType.FeedbackReplied,
                Message = "Respondemos ao seu pedido.",
                RedirectUrl = $"/overview?feedback={ticket.Id}",
                DeduplicationKey = $"feedback-replied:{ticket.Id}",
                CreatedAt = now
            });
            await db.SaveChangesAsync(ct);
        }
        await tx.CommitAsync(ct);

        var (to, language, message) = (ticket.User.Email, ticket.User.Language, ticket.Message);
        QueueEmail("resposta a feedback", (email, token) =>
            email.SendFeedbackReplyAsync(to, message, reply, $"{BaseUrl}/overview?feedback={id}", language, token));
        return ReplyResult.Ok;
    }

    /// <summary>A captura é opcional: se o armazenamento falhar, o pedido guarda-se na mesma.</summary>
    private async Task<string?> TryUploadAsync(Guid ticketId, byte[]? image, CancellationToken ct)
    {
        if (image == null || ImageUpload.ContentType(image) is not { } contentType) return null;
        try
        {
            var path = $"feedback/{ticketId:N}";
            await services.GetRequiredService<IFileStorageService>().UploadAsync(path, image, contentType, ct);
            return path;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogError(ex, "Falhou o envio da captura de ecrã do pedido {TicketId}.", ticketId);
            return null;
        }
    }

    /// <summary>O pedido já está guardado: um email que não entre na fila fica só registado nos logs.</summary>
    private void QueueEmail(string description, Func<IEmailService, CancellationToken, Task> send)
    {
        if (!backgroundTasks.TryEnqueue(description, (sp, token) => send(sp.GetRequiredService<IEmailService>(), token)))
            logger.LogError("Fila de emails cheia: não foi enviado o email \"{Description}\".", description);
    }

    private static string TypeName(FeedbackType type) => type switch
    {
        FeedbackType.Bug => "Problema ou erro",
        FeedbackType.Question => "Dúvida",
        FeedbackType.Suggestion => "Sugestão",
        FeedbackType.Billing => "Subscrição e pagamentos",
        _ => "Outro"
    };

    private static FeedbackDto ToDto(FeedbackTicket t) => new(t.Id, t.Type, t.Status, t.Message, t.Reply, t.CreatedAt, t.RepliedAt);

    private static readonly Expression<Func<FeedbackTicket, AdminFeedbackDto>> ToAdminDto = t => new AdminFeedbackDto(
        t.Id, t.Type, t.Status, t.Message, t.Reply, t.CreatedAt, t.RepliedAt,
        (t.User!.FirstName + " " + t.User.LastName).Trim(), t.User.Email, t.Page, t.Plan, t.Browser, t.Language, t.ScreenshotPath != null);
}
