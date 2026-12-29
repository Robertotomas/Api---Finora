using System.ComponentModel.DataAnnotations;

namespace Finora.Application.DTOs.Auth;

public record ChangePasswordRequest
{
    [Required]
    public string CurrentPassword { get; init; } = string.Empty;

    [Required]
    [MinLength(8, ErrorMessage = "A password deve ter pelo menos 8 caracteres.")]
    [RegularExpression(@"^(?=.*[a-z])(?=.*[A-Z])(?=.*\d).{8,}$",
        ErrorMessage = "A password deve conter maiúscula, minúscula e número.")]
    public string NewPassword { get; init; } = string.Empty;
}
