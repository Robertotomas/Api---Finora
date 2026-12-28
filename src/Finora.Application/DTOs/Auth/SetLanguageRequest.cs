using System.ComponentModel.DataAnnotations;

namespace Finora.Application.DTOs.Auth;

public record SetLanguageRequest
{
    [Required]
    [RegularExpression("^(pt|en)$")]
    public string Language { get; init; } = string.Empty;
}
