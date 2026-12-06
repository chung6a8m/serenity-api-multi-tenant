using Microsoft.AspNetCore;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Cors;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Http.Extensions;
using OpenIddict.Abstractions;
using OpenIddict.Server.AspNetCore;
using SerenityApi.Multitenancy;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Encodings.Web;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace SerenityApi.Authentication;

[ResponseCache(Location = ResponseCacheLocation.None, NoStore = true)]
public sealed class AuthorizationController(
    AccountSignInGate signInGate,
    IOpenIddictApplicationManager applications,
    IAntiforgery antiforgery,
    AuthDbContext database,
    TimeProvider clock) : Controller
{
    private const string CookieScheme = CookieAuthenticationDefaults.AuthenticationScheme;
    private const string ServerScheme = OpenIddictServerAspNetCoreDefaults.AuthenticationScheme;
    private const string TenantConsentField = "tenant_consent";

    private TenantTokenAuthority TenantAuthority => HttpContext.RequestServices.GetRequiredService<TenantTokenAuthority>();
    private ITimeLimitedDataProtector TenantConsentProtector => HttpContext.RequestServices
        .GetRequiredService<IDataProtectionProvider>().CreateProtector("SerenityApi.TenantConsent.v1").ToTimeLimitedDataProtector();

    [HttpGet("/connect/authorize")]
    [HttpPost("/connect/authorize")]
    public async Task<IActionResult> Authorize([FromForm] string? decision, CancellationToken cancellationToken)
    {
        var request = HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The authorization request was not validated by OpenIddict.");
        if (request.HasPromptValue(PromptValues.Login))
        {
            if (!HttpMethods.IsGet(Request.Method))
                return ProtocolError(Errors.LoginRequired);

            var query = new QueryBuilder();
            foreach (var parameter in Request.Query.Where(parameter => parameter.Key != Parameters.Prompt))
                foreach (var value in parameter.Value)
                    query.Add(parameter.Key, value ?? "");
            var returnUrl = Request.PathBase.Add(Request.Path).ToUriComponent() + query.ToQueryString();
            return Challenge(new AuthenticationProperties { RedirectUri = returnUrl }, CookieScheme);
        }

        var cookie = await HttpContext.AuthenticateAsync(CookieScheme);
        var currentUser = await signInGate.ResolveCookieAsync(cookie.Principal, cancellationToken);
        if (currentUser?.FindFirstValue(ClaimTypes.NameIdentifier) is not { } subject ||
            !AccountRevision.TryRead(currentUser, out var revision) ||
            !BrowserLogin.TryRead(cookie.Principal, out var login))
            return RequireLogin(request);

        TenantTokenBinding? tenant = null;
        if (TenantAuthority.Enabled)
        {
            if (!Guid.TryParseExact(request.GetParameter(TenantTokenAuthority.TenantParameter).ToString(), "D", out var tenantId) ||
                await TenantAuthority.SelectAsync(currentUser, tenantId, request.ClientId, cancellationToken) is not { } selected)
                return ProtocolError(Errors.AccessDenied);

            tenant = selected;
        }

        if (await login.RequiresFreshCredentialsAsync(database, subject, request.ClientId!, tenant?.Context.TenantId,
            clock.GetUtcNow(), cancellationToken))
            return RequireLogin(request);
        if (request.HasPromptValue(PromptValues.None))
            return ProtocolError(Errors.ConsentRequired);

        string? tenantConsent = null;
        if (tenant is not null)
        {
            var consentScope = $"{login.Id:D}|{subject}|{request.ClientId}|{tenant.Value}";
            if (HttpMethods.IsGet(Request.Method))
                tenantConsent = TenantConsentProtector.Protect(consentScope, TimeSpan.FromMinutes(10));
            else if (!MatchesTenantConsent(request.GetParameter(TenantConsentField).ToString(), consentScope))
                return ProtocolError(Errors.AccessDenied);
        }

        if (HttpMethods.IsGet(Request.Method))
        {
            var client = await applications.FindByClientIdAsync(request.ClientId!, cancellationToken);
            if (client is null)
                return ProtocolError(Errors.AccessDenied);

            // The request reached this action after OpenIddict validated the client and redirect URI.
            var redirectUri = request.RedirectUri;
            if (string.IsNullOrEmpty(redirectUri))
            {
                var registered = await applications.GetRedirectUrisAsync(client, cancellationToken);
                if (registered.Length != 1)
                    return ProtocolError(Errors.InvalidRequest);

                redirectUri = registered[0];
            }

            var displayName = await applications.GetDisplayNameAsync(client, cancellationToken) ?? request.ClientId!;
            return ConsentPage(displayName, currentUser.Identity!.Name!, request, new Uri(redirectUri), tenant, tenantConsent);
        }

        if (!string.Equals(decision, "Allow", StringComparison.Ordinal))
            return ProtocolError(Errors.AccessDenied);

        var identity = new ClaimsIdentity(ServerScheme);
        identity.SetClaim(Claims.Subject, subject);
        AccountRevision.Attach(identity, revision);
        tenant?.Attach(identity);
        if (ManagedClientGuard.AuthorizationSnapshot(HttpContext) is { } registration)
            ManagedClientGuard.Bind(identity, registration);
        login.Attach(identity);
        identity.SetScopes(request.GetScopes());
        if (request.GetScopes().Any(ProofAuthentication.IsApiScope))
            identity.SetResources(ProofAuthentication.WarehouseAudience);

        // OpenIddict persists the ad-hoc authorization and carries its ID into the code.
        // Permissions and the canonical username are resolved for each API request.
        return SignIn(new ClaimsPrincipal(identity), ServerScheme);
    }

    [HttpPost("/connect/token")]
    [EnableCors(ProofAuthentication.TokenCorsPolicy)]
    [IgnoreAntiforgeryToken]
    public async Task<IActionResult> Exchange(CancellationToken cancellationToken)
    {
        var request = HttpContext.GetOpenIddictServerRequest()
            ?? throw new InvalidOperationException("The token request was not validated by OpenIddict.");
        if (!request.IsAuthorizationCodeGrantType() && !request.IsRefreshTokenGrantType())
            return ProtocolError(Errors.UnsupportedGrantType);
        if (TenantAuthority.Enabled && request.HasParameter(TenantTokenAuthority.TenantParameter))
            return ProtocolError(Errors.InvalidRequest);

        var code = await HttpContext.AuthenticateAsync(ServerScheme);
        if (!code.Succeeded || code.Principal is null ||
            await signInGate.ResolveAsync(code.Principal, cancellationToken) is null)
        {
            return ProtocolError(Errors.InvalidGrant);
        }

        return SignIn(code.Principal, ServerScheme);
    }

    private string AuthorizationUrl() =>
        Request.PathBase.Add(Request.Path).ToUriComponent() + Request.QueryString.ToUriComponent();

    private IActionResult RequireLogin(OpenIddictRequest request) =>
        !HttpMethods.IsGet(Request.Method) || request.HasPromptValue(PromptValues.None)
            ? ProtocolError(Errors.LoginRequired)
            : Challenge(new AuthenticationProperties { RedirectUri = AuthorizationUrl() }, CookieScheme);

    private bool MatchesTenantConsent(string? protectedValue, string expected)
    {
        if (string.IsNullOrEmpty(protectedValue))
            return false;
        try
        {
            return string.Equals(TenantConsentProtector.Unprotect(protectedValue), expected, StringComparison.Ordinal);
        }
        catch (CryptographicException)
        {
            return false;
        }
    }

    private ContentResult ConsentPage(string client, string username, OpenIddictRequest request, Uri redirectUri,
        TenantTokenBinding? tenant, string? tenantConsent)
    {
        var formAction = HtmlEncoder.Default.Encode(Request.PathBase.Add(Request.Path).ToUriComponent());
        var encodedClient = HtmlEncoder.Default.Encode(client);
        var encodedUsername = HtmlEncoder.Default.Encode(username);
        var encodedScopes = HtmlEncoder.Default.Encode(string.Join(", ", request.GetScopes()));
        var accessRequest = string.IsNullOrEmpty(encodedScopes)
            ? "requests authorization."
            : $"requests access to {encodedScopes}.";
        var token = AuthenticationHtml.AntiforgeryInput(antiforgery, HttpContext);
        var protocolFields = AuthorizationFormFields(request);
        var tenantFields = tenant is null ? "" : $"""
            <p>Tenant {tenant.Context.TenantId:D}</p>
            {AuthenticationHtml.HiddenInput(TenantTokenAuthority.TenantParameter, tenant.Context.TenantId.ToString("D"))}
            {AuthenticationHtml.HiddenInput(TenantConsentField, tenantConsent!)}
            """;
        return AuthenticationHtml.Page(Response, "Authorize access", $"""
            <p>Signed in as <strong>{encodedUsername}</strong>.</p>
            <p><strong>{encodedClient}</strong> {accessRequest}</p>
            <form action="{formAction}" method="post">
              {token}
              {protocolFields}
              {tenantFields}
              <button type="submit" name="Decision" value="Allow">Allow</button>
              <button type="submit" name="Decision" value="Deny">Deny</button>
            </form>
            """, consentRedirectUri: redirectUri);
    }

    private static string AuthorizationFormFields(OpenIddictRequest request)
    {
        (string Name, string? Value)[] parameters =
        [
            (Parameters.ClientId, request.ClientId),
            (Parameters.CodeChallenge, request.CodeChallenge),
            (Parameters.CodeChallengeMethod, request.CodeChallengeMethod),
            (Parameters.Nonce, request.Nonce),
            (Parameters.Prompt, request.Prompt),
            (Parameters.RedirectUri, request.RedirectUri),
            (Parameters.ResponseMode, request.ResponseMode),
            (Parameters.ResponseType, request.ResponseType),
            (Parameters.Scope, request.Scope),
            (Parameters.State, request.State)
        ];
        return string.Join('\n', parameters.Where(parameter => parameter.Value is not null)
            .Select(parameter => AuthenticationHtml.HiddenInput(parameter.Name, parameter.Value!)));
    }

    private ForbidResult ProtocolError(string error) => Forbid(new AuthenticationProperties(new Dictionary<string, string?>
    {
        [OpenIddictServerAspNetCoreConstants.Properties.Error] = error
    }), ServerScheme);
}
