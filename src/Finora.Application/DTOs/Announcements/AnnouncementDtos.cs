using System.ComponentModel.DataAnnotations;
using Finora.Domain.Enums;

namespace Finora.Application.DTOs.Announcements;

/// <summary>Novidade publicada, já no idioma de quem lê.</summary>
public record AnnouncementDto(Guid Id, AnnouncementTag Tag, string Title, string Body, string? LinkUrl, string? ImageUrl, DateTime PublishedAt, bool IsNew);

public record AnnouncementsDto(IReadOnlyList<AnnouncementDto> Items, int UnreadCount);

public record AdminAnnouncementDto(
    Guid Id, AnnouncementTag Tag, string TitlePt, string BodyPt, string? TitleEn, string? BodyEn,
    string? LinkUrl, bool HasImage, DateTime? PublishedAt, DateTime CreatedAt);

public class SaveAnnouncementRequest
{
    [EnumDataType(typeof(AnnouncementTag))]
    public AnnouncementTag Tag { get; set; }
    [Required, MaxLength(120)] public string TitlePt { get; set; } = string.Empty;
    [Required, MaxLength(4000)] public string BodyPt { get; set; } = string.Empty;
    [MaxLength(120)] public string? TitleEn { get; set; }
    [MaxLength(4000)] public string? BodyEn { get; set; }
    [MaxLength(500)] public string? LinkUrl { get; set; }
}
