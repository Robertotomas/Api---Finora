using System.Security.Claims;
using Finora.Application.DTOs.Transaction;
using Finora.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[Authorize]
public class TransactionsController : ControllerBase
{
    private readonly ITransactionService _transactionService;
    private readonly IHouseholdService _householdService;
    private readonly ISubscriptionService _subscriptionService;

    public TransactionsController(
        ITransactionService transactionService,
        IHouseholdService householdService,
        ISubscriptionService subscriptionService)
    {
        _transactionService = transactionService;
        _householdService = householdService;
        _subscriptionService = subscriptionService;
    }

    private Guid? UserId
    {
        get
        {
            var id = User.FindFirstValue(ClaimTypes.NameIdentifier);
            return Guid.TryParse(id, out var guid) ? guid : null;
        }
    }


    private async Task<Guid?> ResolveHouseholdIdAsync(CancellationToken cancellationToken)
    {
        // O agregado resolve-se SEMPRE pela BD (nunca pelo claim household_id do JWT, que pode estar
        // desatualizado até 60 min depois de sair de um casal — auditoria de segurança, dez/2026).

        if (UserId is not { } userId)
            return null;
        var household = await _householdService.GetOrCreateForUserAsync(userId, cancellationToken);
        return household?.Id;
    }

    /// <summary>
    /// Get transactions for the current user's household.
    /// </summary>
    /// <param name="accountId">Optional filter by account.</param>
    /// <param name="from">Optional start date (yyyy-MM-dd, inclusive).</param>
    /// <param name="to">Optional end date (yyyy-MM-dd, inclusive).</param>
    /// <param name="limit">Optional max number of results (e.g. 5 for dashboard preview).</param>
    [HttpGet]
    [ProducesResponseType(typeof(IReadOnlyList<TransactionDto>), StatusCodes.Status200OK)]
    public async Task<ActionResult<IReadOnlyList<TransactionDto>>> GetAll(
        [FromQuery] Guid? accountId,
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] int? limit,
        CancellationToken cancellationToken)
    {
        if (UserId == null)
            return NotFound();

        var householdId = await ResolveHouseholdIdAsync(cancellationToken);
        if (householdId == null)
            return NotFound();

        DateTime? fromDate = null;
        DateTime? toDate = null;
        if (!string.IsNullOrWhiteSpace(from) && DateTime.TryParse(from, out var fd))
            fromDate = DateTime.SpecifyKind(fd.Date, DateTimeKind.Utc);
        if (!string.IsNullOrWhiteSpace(to) && DateTime.TryParse(to, out var td))
            toDate = DateTime.SpecifyKind(td.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);

        var transactions = await _transactionService.GetByHouseholdAsync(householdId.Value, UserId!.Value, accountId, fromDate, toDate, limit, cancellationToken);
        return Ok(transactions);
    }

    /// <summary>
    /// Get paginated transactions for the current user's household.
    /// </summary>
    [HttpGet("paged")]
    public async Task<IActionResult> GetPaged(
        [FromQuery] Guid? accountId,
        [FromQuery] string? from,
        [FromQuery] string? to,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 15,
        CancellationToken cancellationToken = default)
    {
        if (UserId == null)
            return NotFound();

        var householdId = await ResolveHouseholdIdAsync(cancellationToken);
        if (householdId == null)
            return NotFound();

        DateTime? fromDate = null;
        DateTime? toDate = null;
        if (!string.IsNullOrWhiteSpace(from) && DateTime.TryParse(from, out var fd))
            fromDate = DateTime.SpecifyKind(fd.Date, DateTimeKind.Utc);
        if (!string.IsNullOrWhiteSpace(to) && DateTime.TryParse(to, out var td))
            toDate = DateTime.SpecifyKind(td.Date.AddDays(1).AddTicks(-1), DateTimeKind.Utc);

        page = Math.Max(1, page);
        pageSize = Math.Clamp(pageSize, 1, 100);

        var (items, totalCount) = await _transactionService.GetByHouseholdPagedAsync(
            householdId.Value, UserId!.Value, accountId, fromDate, toDate, page, pageSize, cancellationToken);

        return Ok(new { items, totalCount, page, pageSize, totalPages = (int)Math.Ceiling((double)totalCount / pageSize) });
    }

    /// <summary>
    /// Get transaction by ID.
    /// </summary>
    [HttpGet("{id:guid}")]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TransactionDto>> GetById(Guid id, CancellationToken cancellationToken)
    {
        if (UserId == null)
            return NotFound();

        var transaction = await _transactionService.GetByIdAsync(id, UserId.Value, cancellationToken);
        return transaction == null ? NotFound() : Ok(transaction);
    }

    /// <summary>
    /// Create a new transaction.
    /// </summary>
    [HttpPost]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status201Created)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TransactionDto>> Create([FromBody] CreateTransactionRequest request, CancellationToken cancellationToken)
    {
        if (UserId == null)
            return NotFound();

        var householdId = await ResolveHouseholdIdAsync(cancellationToken);
        if (householdId == null)
            return NotFound();

        var (_, needsPrimary, _) = await _subscriptionService.GetFreeMultiAccountStateAsync(householdId.Value, cancellationToken);
        if (needsPrimary)
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "FREE_PRIMARY_REQUIRED", message = "Tem mais do que uma conta no plano Free. Escolha a conta principal em Contas antes de adicionar movimentos." });

        if (!await _subscriptionService.CanUseAccountForActivityAsync(householdId.Value, request.AccountId, cancellationToken))
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "FREE_ACCOUNT_LOCKED", message = "No plano Free só pode usar a conta principal. Altere a conta principal em Contas ou elimine contas extra." });

        if (!await _subscriptionService.CanAddTransactionAsync(
                householdId.Value,
                request.Type,
                request.Date.Year,
                request.Date.Month,
                cancellationToken))
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "PLAN_LIMIT", message = "No plano Free só pode adicionar 1 receita e 5 despesas por mês." });

        var transaction = await _transactionService.CreateAsync(request, householdId.Value, UserId.Value, cancellationToken);
        return transaction == null ? NotFound() : CreatedAtAction(nameof(GetById), new { id = transaction.Id }, transaction);
    }

    /// <summary>
    /// Update a transaction.
    /// </summary>
    [HttpPut("{id:guid}")]
    [ProducesResponseType(typeof(TransactionDto), StatusCodes.Status200OK)]
    [ProducesResponseType(StatusCodes.Status400BadRequest)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<ActionResult<TransactionDto>> Update(Guid id, [FromBody] UpdateTransactionRequest request, CancellationToken cancellationToken)
    {
        if (UserId == null)
            return NotFound();

        var existing = await _transactionService.GetByIdAsync(id, UserId.Value, cancellationToken);
        if (existing == null)
            return NotFound();

        var (_, needsPrimary, _) = await _subscriptionService.GetFreeMultiAccountStateAsync(existing.HouseholdId, cancellationToken);
        if (needsPrimary)
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "FREE_PRIMARY_REQUIRED", message = "Tem mais do que uma conta no plano Free. Escolha a conta principal em Contas antes de editar movimentos." });

        if (!await _subscriptionService.CanUseAccountForActivityAsync(existing.HouseholdId, existing.AccountId, cancellationToken)
            || !await _subscriptionService.CanUseAccountForActivityAsync(existing.HouseholdId, request.AccountId, cancellationToken))
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "FREE_ACCOUNT_LOCKED", message = "No plano Free só pode alterar movimentos na conta principal." });

        // Mudar o tipo ou o mês equivale a "acrescentar" um movimento a outro balde da quota Free
        // (sem isto, editar movimentos antigos contornava o limite mensal — auditoria de segurança, dez/2026).
        var movesBucket = request.Type != existing.Type
            || request.Date.Year != existing.Date.Year
            || request.Date.Month != existing.Date.Month;
        if (movesBucket && !await _subscriptionService.CanAddTransactionAsync(
                existing.HouseholdId, request.Type, request.Date.Year, request.Date.Month, cancellationToken))
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "PLAN_LIMIT", message = "No plano Free só pode ter 1 receita e 5 despesas por mês." });

        var transaction = await _transactionService.UpdateAsync(id, request, UserId.Value, cancellationToken);
        return transaction == null ? NotFound() : Ok(transaction);
    }

    /// <summary>
    /// Delete a transaction.
    /// </summary>
    [HttpDelete("{id:guid}")]
    [ProducesResponseType(StatusCodes.Status204NoContent)]
    [ProducesResponseType(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> Delete(Guid id, CancellationToken cancellationToken)
    {
        if (UserId == null)
            return NotFound();

        var deleted = await _transactionService.DeleteAsync(id, UserId.Value, cancellationToken);
        return deleted ? NoContent() : NotFound();
    }
}
