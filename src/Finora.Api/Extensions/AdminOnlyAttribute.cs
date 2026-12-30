using Finora.Infrastructure.Persistence;
using Finora.Infrastructure.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.EntityFrameworkCore;

namespace Finora.Api.Extensions;

/// <summary>
/// Guarda do /admin, aplicada ao controller inteiro (nenhum endpoint novo fica aberto por esquecimento):
/// 1) a conta, relida da BD em cada pedido, tem de ser a configurada no servidor — para todas as outras o endpoint
///    "não existe" (404); 2) tem de haver uma sessão de administração, aberta com o código da app de autenticação
///    (exceto se <c>Admin:RequireCode</c> for false).
/// </summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class AdminOnlyAttribute : TypeFilterAttribute
{
    public const string SessionHeader = "X-Admin-Session";

    public AdminOnlyAttribute() : base(typeof(Filter)) { }

    private sealed class Filter(ApplicationDbContext db, AdminAccess access) : IAsyncAuthorizationFilter
    {
        public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
        {
            var http = context.HttpContext;
            var userId = http.User.GetUserId();
            var user = userId is { } id && access.IsConfigured
                ? await db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == id, http.RequestAborted)
                : null;
            if (!access.IsAdmin(user))
            {
                context.Result = new NotFoundResult();
                return;
            }

            http.Response.Headers.CacheControl = "no-store";
            if (!access.RequiresCode) return;
            if (context.ActionDescriptor.EndpointMetadata.OfType<BeforeAdminCodeAttribute>().Any()) return;
            var renew = !context.ActionDescriptor.EndpointMetadata.OfType<AutomaticRequestAttribute>().Any();
            if (!access.ValidateSession(user!.Id, http.Request.Headers[SessionHeader], DateTime.UtcNow, renew))
                context.Result = new ObjectResult(new { code = "ADMIN_CODE_REQUIRED" }) { StatusCode = StatusCodes.Status403Forbidden };
        }
    }
}

/// <summary>Só para os endpoints que abrem a sessão de administração; a conta continua a ter de ser a certa.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class BeforeAdminCodeAttribute : Attribute;

/// <summary>Pedido que a página faz sozinha (sino): não prolonga a sessão, senão nunca expirava por falta de uso.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class AutomaticRequestAttribute : Attribute;
