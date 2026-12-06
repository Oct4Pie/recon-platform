using System.Security.Claims;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;
using Recon.Core;

namespace Recon.Api;

public static class Identity
{
    public static readonly string[] Roles = ["Analyst", "Approver", "Admin"];

    public static string Actor(ClaimsPrincipal principal) => principal.FindFirstValue("oid") ??
        throw new ForbiddenException("A stable operator identifier is required.");

    public static Operator Operator(ClaimsPrincipal principal) =>
        new(Actor(principal), principal.IsInRole("Analyst") || principal.IsInRole("Admin"),
            principal.IsInRole("Approver") || principal.IsInRole("Admin"));
}

public sealed class LocalIdentity(IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger, UrlEncoder encoder) : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var result = Request.Headers["X-Demo-User"].ToString() switch
        {
            "alex" => Principal("alex", ["Analyst", "Approver"]),
            "blair" => Principal("blair", ["Approver"]),
            "casey" => Principal("casey", ["Admin"]),
            _ => AuthenticateResult.NoResult()
        };
        return Task.FromResult(result);
    }

    private AuthenticateResult Principal(string id, string[] roles)
    {
        var claims = new List<Claim> { new("oid", id), new("name", id) };
        claims.AddRange(roles.Select(role => new Claim("roles", role)));
        var identity = new ClaimsIdentity(claims, Scheme.Name, "name", "roles");
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }
}
