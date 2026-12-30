using Finora.Application.DTOs.Feedback;
using Finora.Domain.Enums;

namespace Finora.Application.Interfaces;

public interface IFeedbackService
{
    /// <summary>Null se o utilizador já atingiu o máximo de pedidos do dia.</summary>
    Task<(FeedbackDto Ticket, bool ScreenshotSaved)?> CreateAsync(Guid userId, CreateFeedback request, CancellationToken ct = default);
    /// <summary>Só os pedidos do próprio.</summary>
    Task<IReadOnlyList<FeedbackDto>> GetMineAsync(Guid userId, CancellationToken ct = default);

    // Só para o /admin
    Task<AdminFeedbackPage> ListAsync(FeedbackStatus? status, FeedbackType? type, int page, CancellationToken ct = default);
    Task<AdminFeedbackDto?> GetAsync(Guid id, CancellationToken ct = default);
    Task<byte[]?> GetScreenshotAsync(Guid id, CancellationToken ct = default);
    /// <summary>False se não existir ou já tiver resposta (o estado fica fechado).</summary>
    Task<bool> SetStatusAsync(Guid id, FeedbackStatus status, CancellationToken ct = default);
    Task<ReplyResult> ReplyAsync(Guid id, string reply, CancellationToken ct = default);
}
