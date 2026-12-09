using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;

namespace Zeno.Controllers;

/// <summary>
/// Página de retorno da connect session. O provedor exige redirect_uri https, então esta rota (https)
/// repassa a query (status=connected|error|canceled, cs, client_ref) para o app.
/// </summary>
[ApiController]
[Route("openfinance")]
[AllowAnonymous]
public class OpenFinanceReturnController : ControllerBase
{
    [HttpGet("retorno")]
    public IActionResult Return() => Redirect("zeno://openfinance/callback" + (Request.QueryString.Value ?? string.Empty));
}
