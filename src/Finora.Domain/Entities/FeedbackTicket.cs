using Finora.Domain.Common;
using Finora.Domain.Enums;

namespace Finora.Domain.Entities;

/// <summary>
/// Pedido enviado pelo utilizador ("Enviar feedback"). Pertence à pessoa e não ao agregado: num casal, só quem o
/// enviou o vê. Tem no máximo uma resposta, definitiva; para continuar, o utilizador envia um pedido novo.
/// </summary>
public class FeedbackTicket : BaseEntity
{
    public Guid UserId { get; set; }
    public User? User { get; set; }

    public FeedbackType Type { get; set; }
    public FeedbackStatus Status { get; set; }
    public string Message { get; set; } = string.Empty;

    // Contexto técnico (nunca dados financeiros)
    public string? Page { get; set; }
    public string? Plan { get; set; }
    public string? Browser { get; set; }
    public string Language { get; set; } = "pt";

    /// <summary>Caminho da captura no armazenamento privado; só o administrador a consegue abrir.</summary>
    public string? ScreenshotPath { get; set; }

    public string? Reply { get; set; }
    public DateTime? RepliedAt { get; set; }
}
