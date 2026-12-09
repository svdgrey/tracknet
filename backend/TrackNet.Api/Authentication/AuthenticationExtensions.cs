using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.OpenIdConnect;
using Microsoft.AspNetCore.Authorization;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace TrackNet.Api.Authentication;

public static class AuthenticationExtensions
{
    public const string UserIdClaim = "tracknet_user_id";
    public const string CookieScheme = "tracknet-session";
    public const string OidcScheme = "oidc";
    public const string SessionVersionClaim = "tracknet_session_version";

    public static void AddTrackNetAuthentication(this WebApplicationBuilder builder)
    {
        builder.AddServerSessions();
        builder.Services.AddScoped<IUserDirectory, UserDirectory>();
        builder.Services.AddScoped<SessionEvents>();
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-XSRF-TOKEN";
            options.Cookie.Name = "tracknet-antiforgery";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });
        var auth = builder.Services.AddAuthentication(CookieScheme).AddCookie(CookieScheme, options =>
        {
            options.Cookie.Name = builder.Configuration["Authentication:CookieName"] ?? "tracknet-session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = builder.Environment.IsDevelopment() ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.EventsType = typeof(SessionEvents);
        });
        var authority = builder.Configuration["Authentication:Authority"];
        if (!string.IsNullOrWhiteSpace(authority))
        {
            var origin = builder.Configuration["Authentication:PublicOrigin"]?.TrimEnd('/')
                ?? throw new InvalidOperationException("Authentication:PublicOrigin is required.");
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                (!builder.Environment.IsDevelopment() && uri.Scheme != "https"))
                throw new InvalidOperationException("Authentication:PublicOrigin must be an absolute HTTPS origin.");
            auth.AddOpenIdConnect(OidcScheme, options =>
            {
                options.Authority = authority;
                options.ClientId = builder.Configuration["Authentication:ClientId"] ?? "tracknet-web";
                options.ClientSecret = builder.Configuration["Authentication:ClientSecret"];
                options.SignInScheme = CookieScheme;
                options.ResponseType = OpenIdConnectResponseType.Code;
                options.ResponseMode = OpenIdConnectResponseMode.Query;
                options.UsePkce = true;
                options.MapInboundClaims = false;
                options.RequireHttpsMetadata = !builder.Environment.IsDevelopment();
                options.SaveTokens = true; // Only id_token is retained in the server-side ticket for provider logout.
                options.Scope.Clear();
                options.Scope.Add("openid");
                options.Scope.Add("profile");
                options.NonceCookie.SameSite = SameSiteMode.Lax;
                options.CorrelationCookie.SameSite = SameSiteMode.Lax;
                if (builder.Environment.IsDevelopment())
                {
                    options.NonceCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                    options.CorrelationCookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                }
                options.Events.OnRedirectToIdentityProvider = context =>
                {
                    context.ProtocolMessage.RedirectUri = origin + "/signin-oidc";
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToIdentityProviderForSignOut = context =>
                {
                    context.ProtocolMessage.PostLogoutRedirectUri = origin + "/signout-callback-oidc";
                    return Task.CompletedTask;
                };
                options.Events.OnTokenValidated = async context =>
                {
                    var user = await ResolveUser(context.Principal!, context.HttpContext);
                    if (user is null) { context.Fail("Account is not linked or is disabled."); return; }
                    context.Principal = BuildPrincipal(context.Principal!, user);
                };
                options.Events.OnRemoteFailure = context =>
                {
                    context.HandleResponse();
                    context.Response.Redirect(origin + "/login?error=authentication");
                    return Task.CompletedTask;
                };
                options.Events.OnTicketReceived = context =>
                {
                    // API authorization uses our session, not provider access/refresh tokens.
                    // Keep only the logout hint in the server-side ticket.
                    if (context.Properties is { } properties)
                    {
                        var logoutTokens = properties.GetTokens()
                            .Where(token => token.Name == "id_token").ToArray();
                        properties.StoreTokens(logoutTokens);
                    }
                    return Task.CompletedTask;
                };
            });
        }
        builder.Services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().Build());
    }

    public static void MapTrackNetAuthentication(this WebApplication app)
    {
        app.MapGet("/api/auth/login", async (HttpContext context, IAuthenticationSchemeProvider schemes) =>
        {
            if (await schemes.GetSchemeAsync(OidcScheme) is null)
                return Results.Problem(statusCode: 503, title: "Identity provider is not configured.");
            return Results.Challenge(new AuthenticationProperties { RedirectUri = "/" }, [OidcScheme]);
        }).AllowAnonymous();

        app.MapGet("/api/auth/me", async (HttpContext context) =>
        {
            var user = context.Items[typeof(CurrentUser)] as CurrentUser ?? await ResolveUser(context.User, context);
            context.Response.Headers.CacheControl = "no-store";
            return user is null ? Results.Unauthorized() : Results.Ok(user);
        });

        app.MapGet("/api/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            context.Response.Cookies.Append("XSRF-TOKEN", tokens.RequestToken!, new CookieOptions
            {
                HttpOnly = false, SameSite = SameSiteMode.Strict, Path = "/",
                Secure = !app.Environment.IsDevelopment() || context.Request.IsHttps
            });
            context.Response.Headers.CacheControl = "no-store";
            return Results.NoContent();
        });

        app.MapPost("/api/auth/logout", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            try { await antiforgery.ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            // Submit a browser form, not fetch: follow the provider's logout redirects at top level.
            return Results.SignOut(new AuthenticationProperties { RedirectUri = "/login?loggedOut=1" }, [CookieScheme, OidcScheme]);
        });
    }

    internal static async Task<CurrentUser?> ResolveUser(ClaimsPrincipal principal, HttpContext context)
    {
        if (!int.TryParse(principal.FindFirstValue(UserIdClaim), NumberStyles.None, CultureInfo.InvariantCulture, out var id)) return null;
        return await context.RequestServices.GetRequiredService<IUserDirectory>().FindEnabledAsync(id, context.RequestAborted);
    }

    internal static ClaimsPrincipal BuildPrincipal(ClaimsPrincipal original, CurrentUser user)
    {
        var identity = new ClaimsIdentity(original.Claims.Where(c => c.Type != ClaimTypes.Role && c.Type != ClaimTypes.Name && c.Type != SessionVersionClaim), CookieScheme);
        identity.AddClaim(new Claim(SessionVersionClaim, user.SessionVersion));
        identity.AddClaim(new Claim(ClaimTypes.Name, user.Username));
        identity.AddClaim(new Claim(ClaimTypes.Role, user.Role));
        return new(identity);
    }
}

public sealed class SessionEvents : CookieAuthenticationEvents
{
    public override async Task ValidatePrincipal(CookieValidatePrincipalContext context)
    {
        var user = await AuthenticationExtensions.ResolveUser(context.Principal!, context.HttpContext);
        if (user is null || (context.Principal!.FindFirstValue(AuthenticationExtensions.SessionVersionClaim) ?? "") != user.SessionVersion)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(AuthenticationExtensions.CookieScheme);
            return;
        }
        context.ReplacePrincipal(AuthenticationExtensions.BuildPrincipal(context.Principal!, user));
        context.HttpContext.Items[typeof(CurrentUser)] = user;
    }
    public override Task RedirectToLogin(RedirectContext<CookieAuthenticationOptions> context)
    { context.Response.StatusCode = 401; return Task.CompletedTask; }
    public override Task RedirectToAccessDenied(RedirectContext<CookieAuthenticationOptions> context)
    { context.Response.StatusCode = 403; return Task.CompletedTask; }
}
