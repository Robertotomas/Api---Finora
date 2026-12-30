using Finora.Application.Interfaces;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Finora.Api.Controllers;

/// <summary>Datas fiscais do Calendário (só leitura; editam-se no backoffice).</summary>
[ApiController]
[Route("api/tax-dates")]
[Authorize]
public class TaxDatesController(ITaxDateService taxDates) : ControllerBase
{
    [HttpGet]
    public async Task<IActionResult> GetAll(CancellationToken ct) => Ok(await taxDates.GetAllAsync(ct));
}
