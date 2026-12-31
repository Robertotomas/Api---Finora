using Finora.Domain.Common;

namespace Finora.Domain.Entities;

public class SavingsObjective : BaseEntity
{
    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;

    public string Name { get; set; } = string.Empty;
    public decimal TargetAmount { get; set; }
    public DateOnly? TargetDate { get; set; }
    public int SortOrder { get; set; }
    public DateTime? CompletedAt { get; set; }

    /// <summary>
    /// Quando o objetivo concluído foi liquidado (o utilizador confirmou que
    /// registou a despesa real). Continua a aparecer no histórico, mas deixa
    /// de reservar valor do pool de poupança.
    /// </summary>
    public DateTime? LiquidatedAt { get; set; }

    /// <summary>Avisar no sino quando o progresso chegar a esta percentagem (1–100); null = sem aviso.</summary>
    public int? NotifyAtPercent { get; private set; }

    /// <summary>Quando o aviso ficou tratado (enviado, ou já atingido ao ser escolhido); null = à espera.</summary>
    public DateTime? NoticeHandledAt { get; private set; }

    /// <summary>
    /// Define valor alvo e aviso. Só muda o estado do aviso se um deles mudar; se a percentagem escolhida já estiver
    /// atingida, não há nada a avisar (o utilizador está a ver o progresso).
    /// </summary>
    public void SetTarget(decimal targetAmount, int? notifyAtPercent, decimal availablePool, DateTime utcNow)
    {
        if (targetAmount == TargetAmount && notifyAtPercent == NotifyAtPercent) return;
        TargetAmount = targetAmount;
        NotifyAtPercent = notifyAtPercent;
        NoticeHandledAt = HasReachedNotice(availablePool) ? utcNow : null;
    }

    /// <summary>O progresso (poupança disponível / valor alvo) já chegou à percentagem do aviso?</summary>
    public bool HasReachedNotice(decimal availablePool) =>
        NotifyAtPercent is { } percent && TargetAmount > 0 && availablePool * 100m >= TargetAmount * percent;
}
