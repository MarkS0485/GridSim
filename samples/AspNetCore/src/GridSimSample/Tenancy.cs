using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace GridSimSample;

/// <summary>
/// The tenant of a request, from its <c>X-Api-Key</c> header. With no tenants configured every caller is
/// <see cref="Public"/>. With tenants configured, a request to <c>/api</c> without a valid key is answered 401 before any
/// GridSim code runs. Keys are compared in fixed time. A production host would use its own authentication scheme (JWT
/// bearer, client certificates, an organisation's single sign-on) and take the tenant from a claim; the rest of the sample
/// only reads <see cref="Of"/>.
/// </summary>
public sealed class TenantMiddleware(RequestDelegate next, IOptions<GridSimOptions> options)
{
    /// <summary>The tenant of an open API.</summary>
    public const string Public = "public";

    private const string ItemKey = "gridsim.tenant";

    /// <summary>The tenant this middleware resolved for the request.</summary>
    public static string Of(HttpContext http)
    {
        ArgumentNullException.ThrowIfNull(http);
        return http.Items[ItemKey] as string ?? Public;
    }

    /// <summary>Resolve the tenant, or answer 401.</summary>
    public async Task InvokeAsync(HttpContext http, IProblemDetailsService problems)
    {
        ArgumentNullException.ThrowIfNull(http);
        ArgumentNullException.ThrowIfNull(problems);
        Dictionary<string, string> tenants = options.Value.Tenants;
        if (tenants.Count > 0)
        {
            byte[] given = Encoding.UTF8.GetBytes(http.Request.Headers["X-Api-Key"].ToString());
            string? tenant = given.Length == 0 ? null
                : tenants.FirstOrDefault(t => CryptographicOperations.FixedTimeEquals(given, Encoding.UTF8.GetBytes(t.Value))).Key;
            if (tenant is null)
            {
                http.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await problems.WriteAsync(new ProblemDetailsContext
                {
                    HttpContext = http,
                    ProblemDetails = new ProblemDetails
                    {
                        Status = StatusCodes.Status401Unauthorized,
                        Title = "An API key is required.",
                        Detail = "Send the tenant's key in the X-Api-Key header.",
                    },
                }).ConfigureAwait(false);
                return;
            }
            http.Items[ItemKey] = tenant;
        }
        await next(http).ConfigureAwait(false);
    }
}
