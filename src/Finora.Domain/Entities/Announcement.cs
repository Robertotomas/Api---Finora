using Finora.Domain.Common;
using Finora.Domain.Enums;

namespace Finora.Domain.Entities;

/// <summary>Novidade mostrada na app. Sem <see cref="PublishedAt"/> é um rascunho, visível só no /admin.</summary>
public class Announcement : BaseEntity
{
    public AnnouncementTag Tag { get; set; }
    public string TitlePt { get; set; } = string.Empty;
    public string BodyPt { get; set; } = string.Empty;
    /// <summary>Inglês opcional: em falta, mostra-se o português.</summary>
    public string? TitleEn { get; set; }
    public string? BodyEn { get; set; }
    /// <summary>Página da app ("/goals") ou endereço https.</summary>
    public string? LinkUrl { get; set; }
    public string? ImagePath { get; set; }
    public DateTime? PublishedAt { get; set; }
}

/// <summary>Até quando cada utilizador já viu as novidades. Tabela própria: a dos utilizadores é lida em todo o lado.</summary>
public class AnnouncementRead
{
    public Guid UserId { get; set; }
    public User? User { get; set; }
    public DateTime LastSeenAt { get; set; }
}
