using Finora.Domain.Enums;

namespace Finora.Application.DTOs.Feedback;

public record CreateFeedback(FeedbackType Type, string Message, string? Page, string? Browser, string Language, byte[]? Screenshot);

/// <summary>Pedido visto por quem o enviou.</summary>
public record FeedbackDto(Guid Id, FeedbackType Type, FeedbackStatus Status, string Message, string? Reply, DateTime CreatedAt, DateTime? RepliedAt);

/// <summary>Pedido visto no /admin.</summary>
public record AdminFeedbackDto(
    Guid Id, FeedbackType Type, FeedbackStatus Status, string Message, string? Reply, DateTime CreatedAt, DateTime? RepliedAt,
    string UserName, string UserEmail, string? Page, string? Plan, string? Browser, string Language, bool HasScreenshot);

public record AdminFeedbackPage(IReadOnlyList<AdminFeedbackDto> Items, int Total, IReadOnlyDictionary<int, int> CountsByStatus);

public enum ReplyResult { Ok, NotFound, AlreadyReplied }
