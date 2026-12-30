using System.Linq.Expressions;
using Finora.Domain.Common;
using Finora.Domain.Enums;

namespace Finora.Domain.Entities;

public class RecurringTransaction : BaseEntity
{
    public Guid AccountId { get; set; }
    public Account Account { get; set; } = null!;

    public Guid HouseholdId { get; set; }
    public Household Household { get; set; } = null!;

    public TransactionType Type { get; set; }
    public TransactionCategory Category { get; set; }
    public decimal Amount { get; set; }
    public string? Description { get; set; }

    /// <summary>Origem/destino: uma entidade (empresa/serviço) ou uma pessoa.</summary>
    public TransactionEntityType EntityType { get; set; } = TransactionEntityType.Entity;
    /// <summary>Nome da entidade ou da pessoa associada (opcional).</summary>
    public string? EntityName { get; set; }

    public Guid? DestinationAccountId { get; set; }
    public Account? DestinationAccount { get; set; }

    /// <summary>
    /// Membro responsável pela recorrente (só aplicável no plano Couple e fora de transferências).
    /// Null = sem responsável atribuído.
    /// </summary>
    public Guid? ResponsibleUserId { get; set; }
    public User? ResponsibleUser { get; set; }

    /// <summary>Monthly, Quarterly, SemiAnnual or Annual.</summary>
    public RecurringFrequency Frequency { get; set; } = RecurringFrequency.Monthly;

    /// <summary>
    /// Reference/anchor month (1-12) of the first payment for non-monthly frequencies.
    /// When set, the amount is charged in full on each payment month (cash-flow real).
    /// When null, the amount is spread evenly across the 12 months (diluído). Ignored for Monthly.
    /// </summary>
    public int? AnnualMonth { get; set; }

    /// <summary>
    /// Dia do mês (1-31) em que a recorrente acontece. Null = dia 1 (recorrentes antigas).
    /// Nos meses com menos dias acontece no último dia (ver <see cref="DayInMonth"/>).
    /// </summary>
    public int? DayOfMonth { get; set; }

    /// <summary>First month (1-12) when this recurring applies.</summary>
    public int StartMonth { get; set; }
    /// <summary>First year when this recurring applies.</summary>
    public int StartYear { get; set; }
    /// <summary>When removed: first month (exclusive) when it no longer applies. Null = continues indefinitely.</summary>
    public int? EndMonth { get; set; }
    /// <summary>When removed: first year (exclusive) when it no longer applies.</summary>
    public int? EndYear { get; set; }

    /// <summary>
    /// Série de versões: quando uma alteração "a partir de um mês" divide a recorrente, a versão
    /// antiga termina nesse mês e nasce uma nova com o mesmo <c>SeriesId</c> (= Id da 1.ª versão).
    /// Null = nunca foi dividida (a série é ela própria). Usado no "Histórico de valores".
    /// </summary>
    public Guid? SeriesId { get; set; }

    /// <summary>O fim foi posto por o agregado ter passado ao plano Free (e não por quem a criou): retoma-se com um plano pago.</summary>
    public bool PausedByPlan { get; set; }

    /// <summary>Id da série a que esta versão pertence (o próprio Id se nunca foi dividida).</summary>
    public Guid EffectiveSeriesId => SeriesId ?? Id;

    /// <summary>
    /// Pode ser dividida em (ano, mês)? Só se já tinha começado ANTES desse mês (há passado a
    /// proteger) e ainda está ativa nele. Caso contrário a alteração aplica-se à linha toda.
    /// </summary>
    public bool CanSplitAt(int year, int month)
    {
        var startedBefore = StartYear < year || (StartYear == year && StartMonth < month);
        return startedBefore && IsActiveInMonth(year, month);
    }

    /// <summary>
    /// Divide em (ano, mês): esta versão passa a terminar nesse mês (fim exclusivo — os meses
    /// anteriores ficam intactos) e devolve uma CÓPIA que começa nesse mês, com o fim original e o
    /// mesmo <see cref="SeriesId"/>. O chamador aplica os valores novos à cópia.
    /// Pré-condição: <see cref="CanSplitAt"/>.
    /// </summary>
    public RecurringTransaction SplitAt(int year, int month, DateTime nowUtc)
    {
        if (!CanSplitAt(year, month))
            throw new InvalidOperationException("A recorrente não pode ser dividida neste mês.");

        var next = CopyStartingAt(year, month, nowUtc);
        next.EndYear = EndYear;
        next.EndMonth = EndMonth;

        SeriesId = EffectiveSeriesId;
        EndYear = year;
        EndMonth = month;
        UpdatedAt = nowUtc;
        return next;
    }

    /// <summary>Cópia sem fim, na mesma série, a começar neste mês.</summary>
    private RecurringTransaction CopyStartingAt(int year, int month, DateTime nowUtc) => new()
    {
        Id = Guid.NewGuid(),
        SeriesId = EffectiveSeriesId,
        AccountId = AccountId,
        HouseholdId = HouseholdId,
        Type = Type,
        Category = Category,
        Amount = Amount,
        Description = Description,
        EntityType = EntityType,
        EntityName = EntityName,
        DestinationAccountId = DestinationAccountId,
        ResponsibleUserId = ResponsibleUserId,
        Frequency = Frequency,
        AnnualMonth = AnnualMonth,
        DayOfMonth = DayOfMonth,
        StartYear = year,
        StartMonth = month,
        CreatedAt = nowUtc
    };

    /// <summary>Plano Free: o mês de hoje ainda conta por inteiro, os seguintes não.</summary>
    public void PauseAfter(DateOnly today, DateTime nowUtc)
    {
        var next = today.AddMonths(1);
        EndYear = next.Year;
        EndMonth = next.Month;
        PausedByPlan = true;
        UpdatedAt = nowUtc;
    }

    /// <summary>
    /// Voltou a um plano pago. Recomeça este mês, ou no próximo se o dia do pagamento já passou (no Free esse
    /// movimento registou-se à mão: contaria a dobrar). Os meses em pausa ficam sem ela, por isso devolve uma versão
    /// nova da série; ou null se bastou continuar nesta.
    /// </summary>
    public RecurringTransaction? Resume(DateOnly today, DateTime nowUtc)
    {
        static int Index(int year, int month) => year * 12 + month;

        var current = Index(today.Year, today.Month);
        var end = Index(EndYear!.Value, EndMonth ?? 1);
        var from = HasOccurredByDay(today.Year, today.Month, today) ? today.AddMonths(1) : today;
        PausedByPlan = false;
        UpdatedAt = nowUtc;

        var neverCounted = Index(StartYear, StartMonth) >= end;
        var noGap = current < end || Index(from.Year, from.Month) == end;
        if (!noGap && !neverCounted)
        {
            SeriesId = EffectiveSeriesId;
            return CopyStartingAt(from.Year, from.Month, nowUtc);
        }
        if (!noGap) (StartYear, StartMonth) = (from.Year, from.Month);
        EndYear = null;
        EndMonth = null;
        return null;
    }

    /// <summary>Number of payments per year implied by the frequency (12 / 4 / 2 / 1).</summary>
    public int OccurrencesPerYear => Frequency switch
    {
        RecurringFrequency.Monthly => 12,
        RecurringFrequency.Quarterly => 4,
        RecurringFrequency.SemiAnnual => 2,
        RecurringFrequency.Annual => 1,
        _ => 12
    };

    /// <summary>
    /// Amount this recurring contributes to a given calendar month (1-12), assuming it is
    /// already known to be active that month. Monthly: full amount every month. Non-monthly
    /// diluído (AnnualMonth == null): amount × occurrences / 12 every month. Non-monthly real
    /// (AnnualMonth set): full amount on each payment month, 0 otherwise.
    /// </summary>
    public decimal AmountForMonth(int month)
    {
        if (Frequency == RecurringFrequency.Monthly)
            return Amount;

        if (AnnualMonth is null)
            return Math.Round(Amount * OccurrencesPerYear / 12m, 2);

        var interval = 12 / OccurrencesPerYear;
        var diff = ((month - AnnualMonth.Value) % interval + interval) % interval;
        return diff == 0 ? Amount : 0m;
    }

    /// <summary>
    /// Dia efetivo da recorrente num (ano, mês): o dia escolhido, limitado ao último dia do mês
    /// (31 → 30 em abril, 28/29 em fevereiro). Null/fora de 1-31 → dia 1.
    /// ⚠️ Espelhada no frontend (`recurringDayInMonth` em src/types/recurringTransaction.ts).
    /// </summary>
    public int DayInMonth(int year, int month)
    {
        var day = DayOfMonth is >= 1 and <= 31 ? DayOfMonth.Value : 1;
        return Math.Min(day, DateTime.DaysInMonth(year, month));
    }

    /// <summary>
    /// Já aconteceu no mês de <paramref name="today"/>? Meses anteriores contam por inteiro;
    /// no mês corrente só a partir do dia efetivo (<see cref="DayInMonth"/>).
    /// </summary>
    public bool HasOccurredByDay(int year, int month, DateOnly today)
    {
        if (year < today.Year || (year == today.Year && month < today.Month)) return true;
        if (year > today.Year || (year == today.Year && month > today.Month)) return false;
        return today.Day >= DayInMonth(year, month);
    }

    /// <summary>
    /// Regra do "fim exclusivo": uma recorrente está ativa num (ano, mês) sse
    /// início ≤ mês E (sem fim OU fim > mês). O fim é EXCLUSIVO — deixa de contar
    /// no próprio mês de fim. Fonte de verdade partilhada pelo repositório.
    /// <para>
    /// ⚠️ Espelhada em <see cref="ActiveInMonthExpr"/> (versão traduzível pelo EF) e no
    /// frontend (`recurringActiveEnd`/`activeRecurring` em TransactionsView.vue). Manter os
    /// três em sincronia.
    /// </para>
    /// </summary>
    public bool IsActiveInMonth(int year, int month)
    {
        var started = StartYear < year || (StartYear == year && StartMonth <= month);
        var notEnded = EndYear is null || EndYear > year || (EndYear == year && (EndMonth ?? 13) > month);
        return started && notEnded;
    }

    /// <summary>
    /// Versão em árvore de expressão de <see cref="IsActiveInMonth"/>, para o EF Core
    /// conseguir traduzir o predicado para SQL. Mantém a MESMA lógica do método de instância
    /// (garantido por teste de equivalência).
    /// </summary>
    public static Expression<Func<RecurringTransaction, bool>> ActiveInMonthExpr(int year, int month) =>
        r => (r.StartYear < year || (r.StartYear == year && r.StartMonth <= month))
            && (r.EndYear == null || r.EndYear > year || (r.EndYear == year && (r.EndMonth ?? 13) > month));
}
