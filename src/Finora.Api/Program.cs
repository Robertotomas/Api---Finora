using System.Threading.RateLimiting;
using Finora.Api.Extensions;
using Finora.Api.Middleware;
using Finora.Domain.Localization;
using Finora.Infrastructure.Persistence;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);

// Em hosts como o Render, a porta é injetada via env PORT — escutar nela (0.0.0.0).
// Localmente PORT não está definido, por isso mantém o comportamento normal (launchSettings).
var port = Environment.GetEnvironmentVariable("PORT");
if (!string.IsNullOrEmpty(port))
    builder.WebHost.UseUrls($"http://0.0.0.0:{port}");

// appsettings.Local.json overrides (optional, in .gitignore)
builder.Configuration.AddJsonFile("appsettings.Local.json", optional: true, reloadOnChange: true);

// User secrets must load AFTER Local, otherwise empty secrets in Local wipe values from the default Development chain.
if (builder.Environment.IsDevelopment())
    builder.Configuration.AddUserSecrets(typeof(Program).Assembly, optional: true);

builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
    {
        var origins = new List<string>
        {
            "http://localhost:5173",
            "http://127.0.0.1:5173",
            "http://localhost:3000"
        };

        var extra = builder.Configuration["App:CorsOrigins"];
        if (!string.IsNullOrWhiteSpace(extra))
        {
            origins.AddRange(extra.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
        }

        policy.WithOrigins(origins.ToArray())
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()
            .WithExposedHeaders("Retry-After"); // o browser só deixa o JS ler cabeçalhos expostos
    });
});

builder.Services.AddControllers(options => options.Filters.Add<LocalizeMessagesFilter>())
    .AddJsonOptions(options =>
    {
        options.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase;
    });
builder.Services.AddApplicationServices(builder.Configuration);
builder.Services.AddDatabase(builder.Configuration);
builder.Services.AddJwtAuthentication(builder.Configuration);
builder.Services.AddSwaggerWithJwt();
builder.Services.AddHostedService<Finora.Api.Services.MonthlyReportGeneratorHostedService>();
builder.Services.AddHostedService<Finora.Api.Services.NotificationGeneratorHostedService>();
builder.Services.AddHostedService<Finora.Api.Services.MarketDataRefreshHostedService>();
builder.Services.AddHostedService<Finora.Api.Services.BackgroundTaskHostedService>();

// IP real do cliente atrás do proxy do Render: confia só no último salto de X-Forwarded-For
// (o que o proxy acrescenta — entradas escritas pelo cliente ficam à esquerda e são ignoradas).
// Sem isto todos os pedidos pareciam vir do IP do proxy e os limites "por IP" eram um balde único.
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor;
    o.ForwardLimit = 1;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

static string ClientIp(HttpContext ctx) => ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown";

// Id do utilizador com sessão válida (null se o pedido for anónimo ou o token inválido/expirado).
static string? UserSub(HttpContext ctx) => ctx.User.FindFirst("sub")?.Value is { Length: > 0 } sub ? sub : null;

static FixedWindowRateLimiterOptions PerMinute(int permits) => new()
{
    PermitLimit = permits,
    Window = TimeSpan.FromMinutes(1)
};

// Rate limiting. Todas as políticas são PARTICIONADAS (por IP ou por utilizador): um cliente só gasta
// o seu próprio orçamento. (AddFixedWindowLimiter("nome") criava um único balde para toda a gente —
// bastavam 5 pedidos/min de um anónimo para bloquear o login a todos. Auditoria de segurança, dez/2026.)
builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    // Global: com sessão válida, 200 req/min por utilizador (um casal na mesma rede não partilha o
    // orçamento); sem sessão, 80 req/min por IP. O "sub" vem do JWT já validado (UseAuthentication corre antes).
    options.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(ctx =>
        UserSub(ctx) is { } sub
            ? RateLimitPartition.GetFixedWindowLimiter("u:" + sub, _ => PerMinute(200))
            : RateLimitPartition.GetFixedWindowLimiter("ip:" + ClientIp(ctx), _ => PerMinute(80)));

    // Auth anónima (login/registo/reset/confirmação/reenvio): 5 req/min por IP
    options.AddPolicy("auth", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(ctx), _ => PerMinute(5)));

    // Renovação da sessão: mais folgada (várias abas renovam ao mesmo tempo) e separada do login
    options.AddPolicy("refresh", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(ClientIp(ctx), _ => PerMinute(30)));

    // Relatórios (gerar/atualizar PDF): 3 req/min por utilizador (por IP se não houver sessão)
    options.AddPolicy("reports", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            UserSub(ctx) is { } sub ? "u:" + sub : "ip:" + ClientIp(ctx),
            _ => PerMinute(3)));

    // Pagamentos (checkout/portal/sync): cada pedido fala com a API do Stripe — 10 req/min por utilizador
    options.AddPolicy("billing", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            UserSub(ctx) is { } sub ? "u:" + sub : "ip:" + ClientIp(ctx),
            _ => PerMinute(10)));

    // Feedback: cada pedido gera um email e pode trazer uma imagem — 5 em 10 minutos por utilizador
    options.AddPolicy("feedback", ctx =>
        RateLimitPartition.GetFixedWindowLimiter(
            UserSub(ctx) is { } sub ? "u:" + sub : "ip:" + ClientIp(ctx),
            _ => new FixedWindowRateLimiterOptions { PermitLimit = 5, Window = TimeSpan.FromMinutes(10) }));

    options.OnRejected = async (context, cancellationToken) =>
    {
        context.HttpContext.Response.ContentType = "application/json";
        var retryAfter = context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retry)
            ? (int)retry.TotalSeconds
            : 60;
        context.HttpContext.Response.Headers.RetryAfter = retryAfter.ToString();
        await context.HttpContext.Response.WriteAsJsonAsync(new
        {
            message = Texts.T("Demasiados pedidos. Tente novamente dentro de 1 minuto."),
            retryAfterSeconds = retryAfter
        }, cancellationToken);
    };
});

var app = builder.Build();

// IP real do cliente (antes de tudo o que o usa: rate limiting)
app.UseForwardedHeaders();

// CORS must run first so preflight (OPTIONS) requests get proper headers
app.UseCors();
app.UseMiddleware<RequestLanguageMiddleware>(); // antes de quem escreve mensagens (erros, rate limit)
app.UseMiddleware<ExceptionHandlingMiddleware>();

// Swagger só em Development: em produção a lista de endpoints não é pública.
if (app.Environment.IsDevelopment())
{
    app.UseSwagger();
    app.UseSwaggerUI(c => c.SwaggerEndpoint("/swagger/v1/swagger.json", "Finora API v1"));
}
else
{
    app.UseHttpsRedirection();
}

// Autenticação ANTES do rate limiter, para os limites conseguirem particionar por utilizador.
app.UseAuthentication();
app.UseRateLimiter();
app.UseAuthorization();
app.MapControllers();

if (app.Environment.IsDevelopment())
    app.MapGet("/", () => Results.Redirect("/swagger"));

// Health check (used by cron-job.org to keep Render awake)
app.MapGet("/api/health", () => Results.Ok(new { status = "ok" }));

// Apply pending migrations on startup
using (var scope = app.Services.CreateScope())
{
    var db = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
    await db.Database.MigrateAsync();
}

app.Run();
