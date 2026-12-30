using Finora.Domain.Enums;

namespace Finora.Application.DTOs.Auth;

public record AuthResponse
{
    public string AccessToken { get; init; } = string.Empty;
    public string? RefreshToken { get; init; }
    public string TokenType { get; init; } = "Bearer";
    public int ExpiresIn { get; init; }
    public UserDto User { get; init; } = null!;
}

public record UserDto
{
    public Guid Id { get; init; }
    public string Email { get; init; } = string.Empty;
    public string FirstName { get; init; } = string.Empty;
    public string LastName { get; init; } = string.Empty;
    public Gender? Gender { get; init; }
    public Guid? HouseholdId { get; init; }
    public string? TimeZoneId { get; init; }
    public string Language { get; init; } = "pt";
    public bool IsCoupleGuest { get; init; }
    public bool? CoupleJoinDataMigrated { get; init; }
    public bool EmailConfirmed { get; init; }

    /// <summary>Conta do backoffice. Calculado da configuração do servidor (nunca gravado); serve só para a app escolher a interface.</summary>
    public bool IsAdmin { get; init; }
}

/// <summary>
/// Resultado do registo. No fluxo normal exige confirmação de email
/// (<see cref="RequiresEmailConfirmation"/> = true, sem sessão iniciada). Em convites de
/// casal o email já está provado, por isso devolve <see cref="Auth"/> e inicia sessão logo.
/// </summary>
public record RegisterResult
{
    public bool RequiresEmailConfirmation { get; init; }
    public AuthResponse? Auth { get; init; }
    public string Email { get; init; } = string.Empty;
}
