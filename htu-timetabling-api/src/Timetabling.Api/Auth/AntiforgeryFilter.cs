using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Mvc.ViewFeatures;

namespace Timetabling.Api.Auth;

/// <summary>
/// Antiforgery check for state-changing requests (FR-001, D-32; aspnet-core-api skill): every POST/PUT/PATCH/DELETE
/// must carry the X-XSRF-TOKEN header matching the antiforgery cookie, unless the action says
/// <c>[IgnoreAntiforgeryToken]</c> (only login). It does what MVC's AutoValidateAntiforgeryToken does, without the
/// Razor view services that attribute needs. A missing or wrong token gives 400 ProblemDetails.
/// </summary>
public sealed class AntiforgeryFilter(IAntiforgery antiforgery) : IAsyncAuthorizationFilter
{
    public async Task OnAuthorizationAsync(AuthorizationFilterContext context)
    {
        var method = context.HttpContext.Request.Method;
        if (HttpMethods.IsGet(method) || HttpMethods.IsHead(method) || HttpMethods.IsOptions(method) || HttpMethods.IsTrace(method)) return;
        if (context.ActionDescriptor.EndpointMetadata.OfType<IAntiforgeryPolicy>().LastOrDefault() is IgnoreAntiforgeryTokenAttribute) return;
        try
        {
            await antiforgery.ValidateRequestAsync(context.HttpContext);
        }
        catch (AntiforgeryValidationException)
        {
            context.Result = new ObjectResult(new ProblemDetails
            {
                Status = StatusCodes.Status400BadRequest,
                Title = "Antiforgery token missing or invalid.",
                Detail = $"Send the {AuthSetup.AntiforgeryHeader} header with the value of the {AuthSetup.AntiforgeryTokenCookie} cookie (GET /api/auth/antiforgery issues one).",
            }) { StatusCode = StatusCodes.Status400BadRequest, ContentTypes = { "application/problem+json" } };
        }
    }
}
