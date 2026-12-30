using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Finora.Application.DTOs.Auth;
using Finora.Application.Exceptions;
using Finora.Application.Interfaces;
using Finora.Application.Options;
using Finora.Domain.Entities;
using Finora.Domain.Enums;
using Finora.Domain.Localization;
using Finora.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

namespace Finora.Infrastructure.Services;

public class AuthService : IAuthService
{
    private readonly IUserRepository _userRepository;
    private readonly IHouseholdRepository _householdRepository;
    private readonly ISubscriptionRepository _subscriptionRepository;
    private readonly ICoupleInvitationService _coupleInvitationService;
    private readonly IEmailService _emailService;
    private readonly IBackgroundTaskQueue _backgroundTasks;
    private readonly ApplicationDbContext _dbContext;
    private readonly JwtOptions _jwtOptions;
    private readonly AppOptions _appOptions;
    private readonly AdminAccess _adminAccess;



    private static readonly TimeSpan RefreshTokenLifetime = TimeSpan.FromDays(30);
    private static readonly TimeSpan PasswordResetLifetime = TimeSpan.FromHours(1);
    private static readonly TimeSpan EmailConfirmationLifetime = TimeSpan.FromHours(24);

    public AuthService(
        IUserRepository userRepository,
        IHouseholdRepository householdRepository,
        ISubscriptionRepository subscriptionRepository,
        ICoupleInvitationService coupleInvitationService,
        IEmailService emailService,
        IBackgroundTaskQueue backgroundTasks,
        ApplicationDbContext dbContext,
        IOptions<JwtOptions> jwtOptions,
        IOptions<AppOptions> appOptions,
        AdminAccess adminAccess)
    {
        _userRepository = userRepository;
        _householdRepository = householdRepository;
        _subscriptionRepository = subscriptionRepository;
        _coupleInvitationService = coupleInvitationService;
        _emailService = emailService;
        _backgroundTasks = backgroundTasks;
        _dbContext = dbContext;
        _jwtOptions = jwtOptions.Value;
        _appOptions = appOptions.Value;
        _adminAccess = adminAccess;
    }

    public async Task<RegisterResult> RegisterAsync(RegisterRequest request, CancellationToken cancellationToken = default)
    {
        var emailNorm = request.Email.Trim().ToLowerInvariant();

        if (!string.IsNullOrWhiteSpace(request.InviteToken))
        {
            var ctx = await _coupleInvitationService.PrepareNewUserInviteAsync(emailNorm, request.InviteToken, cancellationToken);
            if (ctx == null)
                throw new InvalidOperationException("Convite inválido ou expirado.");

            if (await _userRepository.ExistsByEmailAsync(emailNorm, cancellationToken))
                throw new InvalidOperationException("Já existe uma conta com este email.");

            var invitedUser = new User
            {
                Id = Guid.NewGuid(),
                Email = emailNorm,
                PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password, BCrypt.Net.BCrypt.GenerateSalt(10)),
                FirstName = request.FirstName.Trim(),
                LastName = request.LastName.Trim(),
                Gender = request.Gender,
                TimeZoneId = NormalizeTimeZone(request.TimeZoneId),
                Language = Texts.Current,
                HouseholdId = ctx.TargetHouseholdId,
                IsCoupleGuest = true,
                CoupleJoinDataMigrated = null,
                // Convite de casal: o email já foi provado ao receber o link/OTP → auto-confirmado.
                EmailConfirmed = true,
                CreatedAt = DateTime.UtcNow
            };

            await _userRepository.CreateAsync(invitedUser, cancellationToken);
            await _coupleInvitationService.CompleteNewUserInviteAsync(ctx.InvitationId, cancellationToken);
            var auth = await GenerateAuthResponseAsync(invitedUser, cancellationToken);
            return new RegisterResult { RequiresEmailConfirmation = false, Auth = auth, Email = invitedUser.Email };
        }

        if (await _userRepository.ExistsByEmailAsync(request.Email, cancellationToken))
            throw new InvalidOperationException("Já existe uma conta com este email.");

        var household = new Household
        {
            Id = Guid.NewGuid(),
            Type = HouseholdType.Individual,
            Name = string.Empty, // por defeito: a app mostra os nomes dos membros
            CreatedAt = DateTime.UtcNow
        };
        await _householdRepository.CreateAsync(household, cancellationToken);

        await _subscriptionRepository.CreateAsync(new Subscription
        {
            Id = Guid.NewGuid(),
            HouseholdId = household.Id,
            Plan = SubscriptionPlan.Free,
            Status = SubscriptionStatus.Active,
            StartedAt = DateTime.UtcNow,
            ExpiresAt = null,
            CreatedAt = DateTime.UtcNow
        }, cancellationToken);

        var user = new User
        {
            Id = Guid.NewGuid(),
            Email = request.Email.Trim().ToLowerInvariant(),
            PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.Password, BCrypt.Net.BCrypt.GenerateSalt(10)),
            FirstName = request.FirstName.Trim(),
            LastName = request.LastName.Trim(),
            Gender = request.Gender,
            TimeZoneId = NormalizeTimeZone(request.TimeZoneId),
            Language = Texts.Current,
            HouseholdId = household.Id,
            // Registo normal: só pode entrar depois de confirmar o email.
            EmailConfirmed = false,
            CreatedAt = DateTime.UtcNow
        };

        await _userRepository.CreateAsync(user, cancellationToken);

        // A conta já existe; se o envio do email falhar, o utilizador pode reenviar a partir
        // do ecrã de confirmação ou do login. Não fazemos a criação da conta depender disso.
        try
        {
            await IssueEmailConfirmationAsync(user, cancellationToken);
        }
        catch
        {
            // ignorado de propósito (ver comentário acima)
        }

        return new RegisterResult { RequiresEmailConfirmation = true, Email = user.Email };
    }

    public async Task<AuthResponse> LoginAsync(LoginRequest request, string? clientIp = null, CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == request.Email.ToLower(), cancellationToken);

        if (user == null)
            throw new UnauthorizedAccessException("Email ou palavra-passe incorretos.");

        // Bloqueio por (conta, IP) — ver LoginThrottle: falhas de outra pessoa não bloqueiam o dono.
        var throttleKey = LoginThrottle.Key(user.Id, clientIp);
        var now = DateTime.UtcNow;
        if (LoginThrottle.Shared.LockedMinutesRemaining(throttleKey, now) is { } remaining)
            throw new UnauthorizedAccessException($"Demasiadas tentativas falhadas. Tente novamente em {remaining} minuto(s).");

        if (!BCrypt.Net.BCrypt.Verify(request.Password, user.PasswordHash))
        {
            if (LoginThrottle.Shared.RegisterFailure(throttleKey, now))
                throw new UnauthorizedAccessException($"Demasiadas tentativas falhadas. Tente novamente em {(int)LoginThrottle.LockoutDuration.TotalMinutes} minutos.");
            throw new UnauthorizedAccessException("Email ou palavra-passe incorretos.");
        }
        LoginThrottle.Shared.Reset(throttleKey);

        // Password correta: bloquear se o email ainda não foi confirmado.
        // (Verificado só após a password para não revelar o estado a quem erra a password.)
        if (!user.EmailConfirmed)
            throw new EmailNotConfirmedException(user.Email);

        // Reset on success
        var needsSave = false;
        if (user.FailedLoginAttempts > 0 || user.LockedUntil.HasValue)
        {
            user.FailedLoginAttempts = 0;
            user.LockedUntil = null;
            needsSave = true;
        }

        // Update timezone from browser on each login
        var tz = NormalizeTimeZone(request.TimeZoneId);
        if (tz != null && tz != user.TimeZoneId)
        {
            user.TimeZoneId = tz;
            user.UpdatedAt = DateTime.UtcNow;
            needsSave = true;
        }

        if (needsSave)
            await _dbContext.SaveChangesAsync(cancellationToken);

        return await GenerateAuthResponseAsync(user, cancellationToken);
    }

    public async Task<AuthResponse> RefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        var tokenHash = HashToken(refreshToken);

        var stored = await _dbContext.RefreshTokens
            .Include(rt => rt.User)
            .FirstOrDefaultAsync(rt => rt.TokenHash == tokenHash && !rt.IsRevoked, cancellationToken);

        if (stored == null)
            throw new UnauthorizedAccessException("Refresh token inválido.");

        if (stored.ExpiresAt < DateTime.UtcNow)
        {
            stored.IsRevoked = true;
            await _dbContext.SaveChangesAsync(cancellationToken);
            throw new UnauthorizedAccessException("Sessão expirada. Inicie sessão novamente.");
        }

        // Revoke old token (rotation)
        stored.IsRevoked = true;
        await _dbContext.SaveChangesAsync(cancellationToken);

        return await GenerateAuthResponseAsync(stored.User!, cancellationToken);
    }

    public async Task RevokeRefreshTokenAsync(string refreshToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(refreshToken)) return;
        var tokenHash = HashToken(refreshToken);
        // Ter o refresh token é a prova suficiente para o revogar (é o que o logout envia).
        await _dbContext.RefreshTokens
            .Where(rt => rt.TokenHash == tokenHash && !rt.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(rt => rt.IsRevoked, true), cancellationToken);
    }

    public async Task<AuthResponse> RefreshTokenForUserAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken)
            ?? throw new InvalidOperationException("Utilizador não encontrado.");
        return await GenerateAuthResponseAsync(user, cancellationToken);
    }

    public async Task RequestPasswordResetAsync(string email, CancellationToken cancellationToken = default)
    {
        var emailNorm = email.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(emailNorm))
            return;

        var user = await _dbContext.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == emailNorm, cancellationToken);

        // No email enumeration: silently succeed when the account does not exist.
        if (user == null)
            return;

        // Invalidate any previous pending reset tokens for this user.
        await _dbContext.PasswordResetTokens
            .Where(t => t.UserId == user.Id && !t.IsRevoked && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true), cancellationToken);

        var rawToken = InviteTokenHelper.GenerateRawToken();
        var resetToken = new PasswordResetToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = InviteTokenHelper.Hash(rawToken),
            ExpiresAt = DateTime.UtcNow.Add(PasswordResetLifetime),
            IsRevoked = false,
            CreatedAt = DateTime.UtcNow
        };
        _dbContext.PasswordResetTokens.Add(resetToken);
        await _dbContext.SaveChangesAsync(cancellationToken);

        var baseUrl = _appOptions.PublicBaseUrl.TrimEnd('/');
        var resetUrl = $"{baseUrl}/reset-password?token={Uri.EscapeDataString(rawToken)}";
        var language = user.Language;
        await QueueEmailAsync("email de recuperação de password",
            (email, ct) => email.SendPasswordResetLinkAsync(emailNorm, resetUrl, language, ct), cancellationToken);
    }

    public async Task ResetPasswordAsync(string rawToken, string newPassword, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            throw new InvalidOperationException("Pedido inválido ou expirado.");

        var hash = InviteTokenHelper.Hash(rawToken.Trim());

        var token = await _dbContext.PasswordResetTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash && !t.IsRevoked && t.UsedAt == null, cancellationToken);

        if (token == null || token.User == null || token.ExpiresAt < DateTime.UtcNow)
            throw new InvalidOperationException("Pedido inválido ou expirado.");

        var user = token.User;
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(newPassword, BCrypt.Net.BCrypt.GenerateSalt(10));
        user.FailedLoginAttempts = 0;
        user.LockedUntil = null;
        LoginThrottle.Shared.ResetUser(user.Id);
        user.UpdatedAt = DateTime.UtcNow;

        token.UsedAt = DateTime.UtcNow;
        token.IsRevoked = true;
        token.UpdatedAt = DateTime.UtcNow;

        // Revoke all active sessions: the user must re-login with the new password.
        await _dbContext.RefreshTokens
            .Where(rt => rt.UserId == user.Id && !rt.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(rt => rt.IsRevoked, true), cancellationToken);

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    public async Task<AuthResponse> ChangePasswordAsync(Guid userId, ChangePasswordRequest request, string? clientIp = null, CancellationToken cancellationToken = default)
    {
        var user = await _dbContext.Users.FirstOrDefaultAsync(u => u.Id == userId, cancellationToken)
            ?? throw new InvalidOperationException("Utilizador não encontrado.");

        // Mesmo bloqueio do login: uma sessão roubada não serve para adivinhar a palavra-passe atual.
        var throttleKey = LoginThrottle.Key(user.Id, clientIp);
        var now = DateTime.UtcNow;
        if (LoginThrottle.Shared.LockedMinutesRemaining(throttleKey, now) is { } remaining)
            throw new InvalidOperationException($"Demasiadas tentativas falhadas. Tente novamente em {remaining} minuto(s).");

        if (!BCrypt.Net.BCrypt.Verify(request.CurrentPassword, user.PasswordHash))
        {
            LoginThrottle.Shared.RegisterFailure(throttleKey, now);
            throw new InvalidOperationException("A palavra-passe atual está incorreta.");
        }
        if (request.NewPassword == request.CurrentPassword)
            throw new InvalidOperationException("A nova palavra-passe tem de ser diferente da atual.");

        LoginThrottle.Shared.ResetUser(user.Id);
        user.PasswordHash = BCrypt.Net.BCrypt.HashPassword(request.NewPassword, BCrypt.Net.BCrypt.GenerateSalt(10));
        user.UpdatedAt = now;

        await using var tx = await _dbContext.Database.BeginTransactionAsync(cancellationToken);
        await _dbContext.SaveChangesAsync(cancellationToken);
        await _dbContext.RefreshTokens
            .Where(rt => rt.UserId == user.Id && !rt.IsRevoked)
            .ExecuteUpdateAsync(s => s.SetProperty(rt => rt.IsRevoked, true), cancellationToken);
        // Um link de recuperação pedido antes deixa de servir.
        await _dbContext.PasswordResetTokens
            .Where(t => t.UserId == user.Id && !t.IsRevoked && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true), cancellationToken);
        var auth = await GenerateAuthResponseAsync(user, cancellationToken);
        await tx.CommitAsync(cancellationToken);
        return auth;
    }

    public async Task RequestEmailConfirmationAsync(string email, CancellationToken cancellationToken = default)
    {
        var emailNorm = email.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(emailNorm))
            return;

        var user = await _dbContext.Users
            .FirstOrDefaultAsync(u => u.Email.ToLower() == emailNorm, cancellationToken);

        // Sem enumeração de emails: completa em silêncio se não existir ou já estiver confirmado.
        if (user == null || user.EmailConfirmed)
            return;

        await IssueEmailConfirmationAsync(user, cancellationToken);
    }

    public async Task ConfirmEmailAsync(string rawToken, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(rawToken))
            throw new InvalidOperationException("Pedido inválido ou expirado.");

        var hash = InviteTokenHelper.Hash(rawToken.Trim());

        var token = await _dbContext.EmailConfirmationTokens
            .Include(t => t.User)
            .FirstOrDefaultAsync(t => t.TokenHash == hash && !t.IsRevoked && t.UsedAt == null, cancellationToken);

        if (token == null || token.User == null || token.ExpiresAt < DateTime.UtcNow)
            throw new InvalidOperationException("Pedido inválido ou expirado.");

        var user = token.User;
        user.EmailConfirmed = true;
        user.UpdatedAt = DateTime.UtcNow;

        token.UsedAt = DateTime.UtcNow;
        token.IsRevoked = true;
        token.UpdatedAt = DateTime.UtcNow;

        await _dbContext.SaveChangesAsync(cancellationToken);
    }

    /// <summary>Cria um novo token de confirmação (invalidando os pendentes) e envia o email.</summary>
    private async Task IssueEmailConfirmationAsync(User user, CancellationToken cancellationToken)
    {
        await _dbContext.EmailConfirmationTokens
            .Where(t => t.UserId == user.Id && !t.IsRevoked && t.UsedAt == null)
            .ExecuteUpdateAsync(s => s.SetProperty(t => t.IsRevoked, true), cancellationToken);

        var rawToken = InviteTokenHelper.GenerateRawToken();
        _dbContext.EmailConfirmationTokens.Add(new EmailConfirmationToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = InviteTokenHelper.Hash(rawToken),
            ExpiresAt = DateTime.UtcNow.Add(EmailConfirmationLifetime),
            IsRevoked = false,
            CreatedAt = DateTime.UtcNow
        });
        await _dbContext.SaveChangesAsync(cancellationToken);

        var baseUrl = _appOptions.PublicBaseUrl.TrimEnd('/');
        var confirmUrl = $"{baseUrl}/confirm-email?token={Uri.EscapeDataString(rawToken)}";
        var toEmail = user.Email;
        var language = user.Language;
        await QueueEmailAsync("email de confirmação de conta",
            (email, ct) => email.SendEmailConfirmationLinkAsync(toEmail, confirmUrl, language, ct), cancellationToken);
    }

    /// <summary>Envia o email em segundo plano; se a fila não aceitar (cheia/a encerrar), envia já.</summary>
    private Task QueueEmailAsync(string description, Func<IEmailService, CancellationToken, Task> send, CancellationToken cancellationToken)
        => _backgroundTasks.TryEnqueue(description, (services, ct) => send(services.GetRequiredService<IEmailService>(), ct))
            ? Task.CompletedTask
            : send(_emailService, cancellationToken);

    public async Task<UserDto?> GetProfileAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdAsync(userId, cancellationToken);
        return user == null ? null : MapToDto(user);
    }

    public async Task<UserDto?> UpdateProfileAsync(Guid userId, UpdateProfileRequest request, CancellationToken cancellationToken = default)
    {
        var user = await _userRepository.GetByIdTrackedAsync(userId, cancellationToken);
        if (user == null)
            return null;

        user.FirstName = request.FirstName.Trim();
        user.LastName = request.LastName.Trim();
        user.Gender = request.Gender;
        if (request.TimeZoneId != null)
            user.TimeZoneId = string.IsNullOrWhiteSpace(request.TimeZoneId) ? null : request.TimeZoneId.Trim();
        await _userRepository.UpdateAsync(user, cancellationToken);
        return MapToDto(user);
    }

    public Task SetLanguageAsync(Guid userId, string language, CancellationToken cancellationToken = default) =>
        _dbContext.Users
            .Where(u => u.Id == userId)
            .ExecuteUpdateAsync(s => s
                .SetProperty(u => u.Language, Texts.Normalize(language))
                .SetProperty(u => u.UpdatedAt, DateTime.UtcNow), cancellationToken);

    private UserDto MapToDto(User user) => new()
    {
        Id = user.Id,
        Email = user.Email,
        FirstName = user.FirstName,
        LastName = user.LastName,
        Gender = user.Gender,
        HouseholdId = user.HouseholdId,
        TimeZoneId = user.TimeZoneId,
        Language = user.Language,
        IsCoupleGuest = user.IsCoupleGuest,
        CoupleJoinDataMigrated = user.CoupleJoinDataMigrated,
        EmailConfirmed = user.EmailConfirmed,
        IsAdmin = _adminAccess.IsAdmin(user)
    };

    private async Task<AuthResponse> GenerateAuthResponseAsync(User user, CancellationToken cancellationToken)
    {
        var accessToken = GenerateJwtToken(user);
        var expiresIn = _jwtOptions.ExpirationMinutes * 60;

        // Generate refresh token
        var rawRefreshToken = GenerateRawRefreshToken();
        var refreshTokenEntity = new RefreshToken
        {
            Id = Guid.NewGuid(),
            UserId = user.Id,
            TokenHash = HashToken(rawRefreshToken),
            ExpiresAt = DateTime.UtcNow.Add(RefreshTokenLifetime),
            CreatedAt = DateTime.UtcNow,
            IsRevoked = false
        };
        _dbContext.RefreshTokens.Add(refreshTokenEntity);
        await _dbContext.SaveChangesAsync(cancellationToken);

        return new AuthResponse
        {
            AccessToken = accessToken,
            RefreshToken = rawRefreshToken,
            TokenType = "Bearer",
            ExpiresIn = expiresIn,
            User = MapToDto(user)
        };
    }

    private string GenerateJwtToken(User user)
    {
        var key = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(_jwtOptions.Secret));
        var credentials = new SigningCredentials(key, SecurityAlgorithms.HmacSha256);

        var claims = new List<Claim>
        {
            new(JwtRegisteredClaimNames.Sub, user.Id.ToString()),
            new(JwtRegisteredClaimNames.Email, user.Email),
            new(JwtRegisteredClaimNames.Jti, Guid.NewGuid().ToString()),
            new(ClaimTypes.NameIdentifier, user.Id.ToString())
        };
        if (user.HouseholdId.HasValue)
            claims.Add(new Claim("household_id", user.HouseholdId.Value.ToString()));

        var token = new JwtSecurityToken(
            issuer: _jwtOptions.Issuer,
            audience: _jwtOptions.Audience,
            claims: claims,
            expires: DateTime.UtcNow.AddMinutes(_jwtOptions.ExpirationMinutes),
            signingCredentials: credentials
        );

        return new JwtSecurityTokenHandler().WriteToken(token);
    }

    private static string GenerateRawRefreshToken()
    {
        var bytes = RandomNumberGenerator.GetBytes(64);
        return Convert.ToBase64String(bytes);
    }

    private static string HashToken(string token)
    {
        var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(token));
        return Convert.ToHexStringLower(bytes);
    }

    /// <summary>Validates the IANA timezone id; returns null if invalid/empty.</summary>
    private static string? NormalizeTimeZone(string? timeZoneId)
    {
        if (string.IsNullOrWhiteSpace(timeZoneId)) return null;
        var trimmed = timeZoneId.Trim();
        try
        {
            TimeZoneInfo.FindSystemTimeZoneById(trimmed);
            return trimmed;
        }
        catch
        {
            return null;
        }
    }
}
