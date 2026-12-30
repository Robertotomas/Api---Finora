using Finora.Application.DTOs.Household;
using Finora.Application.Interfaces;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;

namespace Finora.Infrastructure.Services;

public class HouseholdService : IHouseholdService
{
    private readonly ApplicationDbContext _db;
    private readonly IHouseholdRepository _householdRepository;
    private readonly IUserRepository _userRepository;
    private readonly ISubscriptionService _subscriptionService;
    private readonly IAccountRepository _accountRepository;
    private readonly INotificationRepository _notificationRepository;
    private readonly IHostEnvironment _hostEnvironment;

    public HouseholdService(
        ApplicationDbContext db,
        IHouseholdRepository householdRepository,
        IUserRepository userRepository,
        ISubscriptionService subscriptionService,
        IAccountRepository accountRepository,
        INotificationRepository notificationRepository,
        IHostEnvironment hostEnvironment)
    {
        _db = db;
        _householdRepository = householdRepository;
        _userRepository = userRepository;
        _subscriptionService = subscriptionService;
        _accountRepository = accountRepository;
        _notificationRepository = notificationRepository;
        _hostEnvironment = hostEnvironment;
    }

    public async Task<HouseholdDto?> GetByIdAsync(Guid id, Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null || !user.HouseholdId.HasValue || user.HouseholdId.Value != id)
            return null;

        var household = await _householdRepository.GetByIdAsync(id, cancellationToken);
        return household == null ? null : await ToDtoAsync(household, cancellationToken);
    }

    public async Task<IReadOnlyList<HouseholdMemberDto>> GetMembersAsync(Guid householdId, Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null || !user.HouseholdId.HasValue || user.HouseholdId.Value != householdId)
            return Array.Empty<HouseholdMemberDto>();

        var members = await _userRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        return members.Select(u => new HouseholdMemberDto
        {
            Id = u.Id,
            FirstName = u.FirstName,
            LastName = u.LastName,
            Email = u.Email
        }).ToList();
    }

    public async Task<HouseholdDto?> GetOrCreateForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdTrackedAsync(userId, cancellationToken);
        if (user == null)
            return null;

        if (user.HouseholdId.HasValue)
        {
            var household = await _householdRepository.GetByIdAsync(user.HouseholdId.Value, cancellationToken);
            return household == null ? null : await ToDtoAsync(household, cancellationToken);
        }

        var newHousehold = new Domain.Entities.Household
        {
            Id = Guid.NewGuid(),
            Type = HouseholdType.Individual,
            Name = string.Empty, // por defeito: a app mostra os nomes dos membros
            CreatedAt = DateTime.UtcNow
        };
        await _householdRepository.CreateAsync(newHousehold, cancellationToken);

        user.HouseholdId = newHousehold.Id;
        user.UpdatedAt = DateTime.UtcNow;
        await _userRepository.UpdateAsync(user, cancellationToken);

        return await ToDtoAsync(newHousehold, cancellationToken);
    }

    public async Task<HouseholdDto?> UpdateAsync(Guid id, UpdateHouseholdRequest request, Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user == null || !user.HouseholdId.HasValue || user.HouseholdId.Value != id)
            return null;

        var household = await _householdRepository.GetByIdTrackedAsync(id, cancellationToken);
        if (household == null)
            return null;

        // O tipo (Individual/Couple) é gerido só pelo servidor (aceitar convite / sair do casal);
        // nunca vem do cliente — era um caminho para obter o plano Couple sem pagar.
        household.Name = request.Name.Trim();
        household.UpdatedAt = DateTime.UtcNow;

        await _householdRepository.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(household, cancellationToken);
    }

    public async Task<HouseholdDto?> SetPrimaryAccountAsync(Guid userId, SetPrimaryAccountRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        if (user?.HouseholdId is not { } householdId)
            return null;

        var accounts = await _accountRepository.GetByHouseholdIdAsync(householdId, cancellationToken);
        if (accounts.All(a => a.Id != request.AccountId))
            return null;

        var household = await _householdRepository.GetByIdTrackedAsync(householdId, cancellationToken);
        if (household == null)
            return null;

        household.PrimaryAccountId = request.AccountId;
        household.UpdatedAt = DateTime.UtcNow;
        await _householdRepository.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(household, cancellationToken);
    }

    public async Task LeaveCoupleHouseholdAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var user = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
                ?? throw new InvalidOperationException("Utilizador não encontrado.");

            if (user.HouseholdId == null)
                throw new InvalidOperationException("Sem agregado.");

            var household = await _db.Households.FirstOrDefaultAsync(h => h.Id == user.HouseholdId, cancellationToken)
                ?? throw new InvalidOperationException("Agregado não encontrado.");

            if (household.Type != HouseholdType.Couple)
                throw new InvalidOperationException("Só pode sair quando o agregado está no plano casal.");

            var members = await _db.Users.Where(u => u.HouseholdId == household.Id).ToListAsync(cancellationToken);
            var now = DateTime.UtcNow;

            var invites = await _db.CoupleInvitations
                .Where(i => i.InviterHouseholdId == household.Id && i.Status == CoupleInvitationStatus.Pending)
                .ToListAsync(cancellationToken);
            foreach (var inv in invites)
            {
                inv.Status = CoupleInvitationStatus.Revoked;
                inv.UpdatedAt = now;
            }

            household.Type = HouseholdType.Individual;
            household.UpdatedAt = now;

            var oldHouseholdId = household.Id;
            var partner = members.FirstOrDefault(m => m.Id != userId);
            var payerLeft = false;

            if (members.Count >= 2)
            {
                household.PartnerLeftNoticeAtUtc = now;

                var newHousehold = new Household
                {
                    Id = Guid.NewGuid(),
                    Type = HouseholdType.Individual,
                    Name = string.Empty, // por defeito: a app mostra os nomes dos membros
                    CreatedAt = now
                };
                _db.Households.Add(newHousehold);

                // A subscrição é de quem a paga (quem convidou) e não é cancelada. Se sair o convidado, fica
                // tudo onde está; se sair quem paga, leva o plano e o cliente do Stripe (cartão e faturas).
                payerLeft = !user.IsCoupleGuest;
                if (payerLeft)
                {
                    foreach (var sub in await _db.Subscriptions
                        .Where(x => x.HouseholdId == household.Id && x.Status == SubscriptionStatus.Active && x.Plan != SubscriptionPlan.Free)
                        .ToListAsync(cancellationToken))
                    {
                        // Linha nova (e não mover a antiga): StartedAt antigo geraria relatórios de meses vazios.
                        sub.Status = SubscriptionStatus.Cancelled;
                        sub.UpdatedAt = now;
                        _db.Subscriptions.Add(new Subscription
                        {
                            Id = Guid.NewGuid(),
                            HouseholdId = newHousehold.Id,
                            Plan = sub.Plan,
                            Status = SubscriptionStatus.Active,
                            StartedAt = now,
                            StripeSubscriptionId = sub.StripeSubscriptionId,
                            CreatedAt = now
                        });
                    }
                    newHousehold.StripeCustomerId = household.StripeCustomerId;
                    household.StripeCustomerId = null;
                }
                user.HouseholdId = newHousehold.Id;
                user.UpdatedAt = now;
            }
            else
            {
                user.UpdatedAt = now;
            }

            // Já não há casal: sem isto, um antigo convidado que depois convidasse alguém continuava "convidado".
            foreach (var member in members)
                member.IsCoupleGuest = false;

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);

            if (partner != null)
            {
                var leaverName = $"{user.FirstName} {user.LastName}".Trim();
                if (string.IsNullOrEmpty(leaverName)) leaverName = user.Email;

                await NotifySplitAsync(oldHouseholdId, partner.Id, payerLeft
                    ? $"{leaverName} saiu do agregado e levou a subscrição. Este agregado passou ao plano Free."
                    : $"{leaverName} saiu do agregado. A sua subscrição continua ativa.", now, cancellationToken);
            }

            await NotifySplitAsync(user.HouseholdId!.Value, userId, payerLeft
                ? "Saiu do agregado. A sua subscrição continua ativa no seu novo agregado."
                : "Saiu do agregado. O seu novo agregado está no plano Free.", now, cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private Task NotifySplitAsync(Guid householdId, Guid userId, string message, DateTime now, CancellationToken cancellationToken) =>
        _notificationRepository.AddAsync(new Notification
        {
            Id = Guid.NewGuid(),
            HouseholdId = householdId,
            UserId = userId,
            Type = NotificationType.SubscriptionExpired,
            Message = message,
            RedirectUrl = "/subscription",
            DeduplicationKey = $"couple-split:{userId}:{now.Ticks}",
            CreatedAt = now
        }, cancellationToken);

    public async Task<HouseholdDto?> DismissPartnerLeftNoticeAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdTrackedAsync(userId, cancellationToken);
        if (user?.HouseholdId is not { } householdId)
            return null;

        var household = await _householdRepository.GetByIdTrackedAsync(householdId, cancellationToken);
        if (household == null)
            return null;

        if (household.PartnerLeftNoticeAtUtc == null)
            return await ToDtoAsync(household, cancellationToken);

        household.PartnerLeftNoticeAtUtc = null;
        household.UpdatedAt = DateTime.UtcNow;
        await _householdRepository.SaveChangesAsync(cancellationToken);
        return await ToDtoAsync(household, cancellationToken);
    }

    public async Task<HouseholdDto?> ResetFinancialDataAsync(Guid userId, string confirmPhrase, CancellationToken cancellationToken = default)
    {
        const string expected = "RECOMECAR";
        if (!string.Equals(confirmPhrase.Trim(), expected, StringComparison.Ordinal))
            throw new InvalidOperationException($"Escreva exatamente {expected} para confirmar.");

        var user = await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException("Utilizador não encontrado.");

        if (user.HouseholdId is not { } householdId)
            throw new InvalidOperationException("Sem agregado.");

        await using var tx = await _db.Database.BeginTransactionAsync(cancellationToken);
        try
        {
            var household = await _db.Households.FirstOrDefaultAsync(h => h.Id == householdId, cancellationToken)
                ?? throw new InvalidOperationException("Agregado não encontrado.");

            var reportRelativePaths = await _db.MonthlyReports
                .Where(m => m.HouseholdId == householdId)
                .Select(m => m.FileRelativePath)
                .ToListAsync(cancellationToken);

            await _db.Transactions.Where(t => t.HouseholdId == householdId).ExecuteDeleteAsync(cancellationToken);
            await _db.RecurringTransactions.Where(r => r.HouseholdId == householdId).ExecuteDeleteAsync(cancellationToken);
            await _db.SavingsObjectives.Where(s => s.HouseholdId == householdId).ExecuteDeleteAsync(cancellationToken);
            await _db.CalendarReminders.Where(r => r.HouseholdId == householdId).ExecuteDeleteAsync(cancellationToken);
            await _db.MonthlyReports.Where(m => m.HouseholdId == householdId).ExecuteDeleteAsync(cancellationToken);

            household.PrimaryAccountId = null;
            household.PartnerLeftNoticeAtUtc = null;
            household.UpdatedAt = DateTime.UtcNow;

            await _db.Accounts.Where(a => a.HouseholdId == householdId).ExecuteDeleteAsync(cancellationToken);

            await _db.SaveChangesAsync(cancellationToken);
            await tx.CommitAsync(cancellationToken);

            DeleteMonthlyReportFiles(reportRelativePaths);
            return await ToDtoAsync(household, cancellationToken);
        }
        catch
        {
            await tx.RollbackAsync(cancellationToken);
            throw;
        }
    }

    private void DeleteMonthlyReportFiles(IEnumerable<string> relativePaths)
    {
        var uploadsRoot = Path.GetFullPath(Path.Combine(_hostEnvironment.ContentRootPath, "uploads"));
        var directoriesTouched = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var relativePath in relativePaths)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
                continue;

            try
            {
                var normalized = relativePath.Replace('/', Path.DirectorySeparatorChar);
                var fullPath = Path.GetFullPath(Path.Combine(uploadsRoot, normalized));

                // Security guard: only delete files inside uploads root.
                if (!fullPath.StartsWith(uploadsRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                var dir = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(dir))
                    directoriesTouched.Add(dir);

                if (File.Exists(fullPath))
                    File.Delete(fullPath);
            }
            catch
            {
                // Best-effort cleanup: DB reset must succeed even if file deletion fails.
            }
        }

        DeleteEmptyDirectories(directoriesTouched, uploadsRoot);
    }

    private static void DeleteEmptyDirectories(HashSet<string> directories, string uploadsRoot)
    {
        foreach (var dir in directories.OrderByDescending(d => d.Length))
        {
            try
            {
                if (string.IsNullOrWhiteSpace(dir) || !Directory.Exists(dir))
                    continue;

                // Security guard: only delete directories inside uploads root.
                if (!dir.StartsWith(uploadsRoot, StringComparison.OrdinalIgnoreCase))
                    continue;

                if (!Directory.EnumerateFileSystemEntries(dir).Any())
                    Directory.Delete(dir);
            }
            catch
            {
                // Best-effort cleanup: ignore failures.
            }
        }
    }

    private async Task<HouseholdDto> ToDtoAsync(Domain.Entities.Household household, CancellationToken cancellationToken)
    {
        var plan = await _subscriptionService.GetActivePlanAsync(household.Id, cancellationToken);
        return new HouseholdDto
        {
            Id = household.Id,
            Type = household.Type,
            Name = household.CustomName,
            CurrentPlan = (plan ?? SubscriptionPlan.Free).ToString(),
            PrimaryAccountId = household.PrimaryAccountId,
            PartnerLeftNoticeAtUtc = household.PartnerLeftNoticeAtUtc
        };
    }
}
