namespace Finora.Domain.Enums;

/// <summary>Tipo de pedido escolhido pelo utilizador (obrigatório).</summary>
public enum FeedbackType
{
    Bug = 0,
    Question = 1,
    Suggestion = 2,
    Billing = 3,
    Other = 4
}

public enum FeedbackStatus
{
    New = 0,
    InProgress = 1,
    /// <summary>Terminado: com resposta (definitiva) ou fechado sem resposta.</summary>
    Closed = 2
}
