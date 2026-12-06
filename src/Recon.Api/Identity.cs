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
        var id = Request.Headers["X-Demo-User"].ToString();
        string[] roles = id switch
        {
            "alex" => ["Analyst", "Approver"],
            "blair" => ["Approver"],
            "casey" => ["Admin"],
            _ => []
        };
        if (roles.Length == 0)
            return Task.FromResult(AuthenticateResult.NoResult());

        var claims = new List<Claim> { new("oid", id), new("name", id) };
        claims.AddRange(roles.Select(role => new Claim("roles", role)));
        var identity = new ClaimsIdentity(claims, Scheme.Name, "name", "roles");
        var ticket = new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(ticket));
    }
}
