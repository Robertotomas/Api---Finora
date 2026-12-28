using System.Text.Json;
using System.Text.Json.Nodes;
using Finora.Domain.Localization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace Finora.Api.Middleware;

/// <summary>
/// Idioma do pedido a partir do cabeçalho <c>X-Lang</c>, que a app envia sempre. Não se usa o Accept-Language:
/// é o do browser e podia não coincidir com o idioma escolhido na app.
/// </summary>
public class RequestLanguageMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context)
    {
        using var _ = Texts.Use(context.Request.Headers["X-Lang"].ToString());
        await next(context);
    }
}

/// <summary>
/// Traduz as mensagens das respostas (<c>message</c>, <c>error</c> e erros de validação) à saída, para os
/// controllers e serviços continuarem a escrever só português.
/// </summary>
public class LocalizeMessagesFilter : IAlwaysRunResultFilter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    public void OnResultExecuting(ResultExecutingContext context)
    {
        if (Texts.Current == Texts.Pt || context.Result is not ObjectResult { Value: { } value } result) return;

        if (value is ValidationProblemDetails problem)
        {
            foreach (var key in problem.Errors.Keys.ToList())
                problem.Errors[key] = problem.Errors[key].Select(Texts.Localize).ToArray();
            return;
        }

        var type = value.GetType();
        if (type.GetProperty("message") == null && type.GetProperty("Error") == null) return;
        if (JsonSerializer.SerializeToNode(value, Json) is not JsonObject body) return;

        foreach (var name in new[] { "message", "error" })
            if (body[name] is JsonValue text && text.TryGetValue<string>(out var message))
                body[name] = Texts.Localize(message);

        result.Value = body;
        result.DeclaredType = typeof(JsonObject);
    }

    public void OnResultExecuted(ResultExecutedContext context) { }
}
