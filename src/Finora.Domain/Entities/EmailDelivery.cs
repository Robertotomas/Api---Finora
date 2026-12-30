namespace Finora.Domain.Entities;

/// <summary>
/// Resultado de cada email que a app tentou enviar (para a "Saúde do sistema" do backoffice).
/// Nunca guarda o destinatário nem o conteúdo.
/// </summary>
public class EmailDelivery
{
    public Guid Id { get; set; }
    public DateTime CreatedAt { get; set; }

    /// <summary>Tipo de email, ex.: "PasswordResetLink".</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Motivo da falha; null = aceite pelo Postmark.</summary>
    public string? Error { get; set; }
}
