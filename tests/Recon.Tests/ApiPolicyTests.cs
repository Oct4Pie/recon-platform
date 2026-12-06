using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Tokens;
using Recon.Core;
using Xunit;

namespace Recon.Tests;

[Collection("SQL")]
public sealed class ApiPolicyTests(SqlFixture fixture)
{
    [Fact]
    public async Task AnonymousAndUnknownUsersCannotReadOperationalData()
    {
        var item = await fixture.SeedBreakAsync();
        await using var factory = fixture.Api();
        using var client = factory.CreateClient();

        foreach (var path in new[]
        {
            "/api/receipts", "/api/receipts/1/quarantine", "/api/runs", $"/api/breaks/{item.Id}",
            $"/api/audit?entity=break&id={item.Id}", $"/api/runs/{item.RunId}/export", "/api/reports/daily?date=2025-09-03"
        })
        {
            using var anonymous = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);

            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("X-Demo-User", "unknown");
            using var unknown = await client.SendAsync(request);
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
        }
    }

    [Fact]
    public async Task OperatorsCanReadSharedBreaksButOnlyPermittedRolesCanWrite()
    {
        var item = await fixture.SeedBreakAsync();
        await using var factory = fixture.Api();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-User", "blair");
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/api/breaks/{item.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/runs", new { BusinessDate = "2025-09-03" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsync("/api/files?name=external-book.csv", new StringContent("data"))).StatusCode);

        client.DefaultRequestHeaders.Remove("X-Demo-User");
        client.DefaultRequestHeaders.Add("X-Demo-User", "alex");
        var alias = new { Side = "Internal", Kind = "Account", Code = "POLICY", Canonical = "A", From = "2025-01-01" };
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync("/api/aliases")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.PostAsJsonAsync("/api/aliases", alias)).StatusCode);

        client.DefaultRequestHeaders.Remove("X-Demo-User");
        client.DefaultRequestHeaders.Add("X-Demo-User", "casey");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/aliases",
            new { alias.Kind, alias.Code, alias.Canonical, alias.From })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync("/api/aliases",
            new { alias.Side, alias.Code, alias.Canonical, alias.From })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync("/api/aliases", alias)).StatusCode);
    }

    [Fact]
    public async Task ProductionRequiresSignedTokensForTheTenantAudienceScopeAndOperator()
    {
        const string tenant = "ad2ca982-6367-4118-85d0-a70307463aa6";
        const string audience = "3f2aeebc-5457-4308-8218-075992143538";
        var issuer = $"https://login.microsoftonline.com/{tenant}/v2.0";
        var key = new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
        var metadata = new OpenIdConnectConfiguration { Issuer = issuer };
        metadata.SigningKeys.Add(key);
        await using var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder => builder
            .UseEnvironment("Production")
            .UseSetting("Demo:Enabled", "true")
            .UseSetting("Entra:TenantId", tenant)
            .UseSetting("Entra:ClientId", audience)
            .UseSetting("Workers:DisableIngestion", "true")
            .UseSetting("Workers:DisableSchedule", "true")
            .UseSetting("ConnectionStrings:Recon", fixture.ConnectionString)
            .ConfigureTestServices(services => services.PostConfigure<JwtBearerOptions>(
                JwtBearerDefaults.AuthenticationScheme, options =>
                    options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(metadata))));
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-User", "casey");

        Assert.Equal(HttpStatusCode.Unauthorized, (await client.GetAsync("/api/runs")).StatusCode);

        async Task<HttpStatusCode> RequestAsync(string tokenIssuer, string tokenAudience, string role,
            string scope, bool hasIdentity = true, bool validSignature = true)
        {
            var claims = new List<Claim> { new("roles", role), new("scp", scope) };
            if (hasIdentity)
                claims.Add(new("oid", "operator"));
            var signingKey = validSignature ? key : new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
            var token = new JwtSecurityToken(tokenIssuer, tokenAudience, claims,
                expires: DateTime.UtcNow.AddMinutes(5), signingCredentials: new(signingKey, SecurityAlgorithms.HmacSha256));
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", new JwtSecurityTokenHandler().WriteToken(token));
            using var response = await client.GetAsync("/api/runs");
            return response.StatusCode;
        }

        Assert.Equal(HttpStatusCode.OK, await RequestAsync(issuer, audience, "Analyst", "other access_as_user"));
        Assert.Equal(HttpStatusCode.Unauthorized, await RequestAsync(issuer + "/wrong", audience, "Analyst", "access_as_user"));
        Assert.Equal(HttpStatusCode.Unauthorized, await RequestAsync(issuer, "wrong", "Analyst", "access_as_user"));
        Assert.Equal(HttpStatusCode.Unauthorized, await RequestAsync(issuer, audience, "Analyst", "access_as_user", validSignature: false));
        Assert.Equal(HttpStatusCode.Forbidden, await RequestAsync(issuer, audience, "Reader", "access_as_user"));
        Assert.Equal(HttpStatusCode.Forbidden, await RequestAsync(issuer, audience, "Analyst", "access_as_user_extra"));
        Assert.Equal(HttpStatusCode.Forbidden, await RequestAsync(issuer, audience, "Analyst", "access_as_user", hasIdentity: false));
    }

    [Fact]
    public async Task MalformedCommandsAndMissingBreaksDoNotCreateAuditEvents()
    {
        var item = await fixture.SeedBreakAsync();
        await using var factory = fixture.Api();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("X-Demo-User", "alex");
        var path = $"/api/breaks/{item.Id}/actions";
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path,
            new { Version = item.Version, Assignee = "Casey" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path,
            new { Action = "Resolve", Version = item.Version, Note = "   " })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path,
            new { Action = 2, Version = item.Version, Note = "Reviewed" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.PostAsJsonAsync(path,
            new { Action = "Comment", Version = "bad base64?", Note = "Reviewed" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await client.PostAsJsonAsync(path,
            new { Action = "Comment", Version = new byte[7], Note = "Reviewed" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await client.PostAsJsonAsync("/api/breaks/9223372036854775807/actions",
            new { Action = "Comment", Version = item.Version, Note = "Reviewed" })).StatusCode);

        using var events = await client.GetAsync($"/api/audit?entity=break&id={item.Id}");
        events.EnsureSuccessStatusCode();
        Assert.Empty((await events.Content.ReadFromJsonAsync<AuditEvent[]>())!);
    }
}
