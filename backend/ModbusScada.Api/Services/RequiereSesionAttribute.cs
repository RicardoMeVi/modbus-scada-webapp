using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;

namespace ModbusScada.Api.Services;

// Rechaza con 401 { motivo = "sin_sesion" } si el pedido no trae el token
// de la sesión abierta con la contraseña de la UTD (ver SesionVerificacion).
// Va en todo lo que escribe en el equipo o en la base desde el panel.
[AttributeUsage(AttributeTargets.Method | AttributeTargets.Class)]
public class RequiereSesionAttribute : Attribute, IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var sesion = context.HttpContext.RequestServices.GetRequiredService<SesionVerificacion>();
        if (!sesion.EsValida(context.HttpContext.Request))
        {
            context.Result = new UnauthorizedObjectResult(new { motivo = "sin_sesion" });
            return;
        }

        await next();
    }
}
