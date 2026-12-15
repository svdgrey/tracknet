using System.Globalization;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.AspNetCore.Authorization;


namespace TrackNet.Api.Authentication;

public static class AuthenticationExtensions
{
    public const string UserIdClaim = "tracknet_user_id";
    public const string CookieScheme = "tracknet-session";

    public const string SessionVersionClaim = "tracknet_session_version";

    public static void AddTrackNetAuthentication(this WebApplicationBuilder builder)
    {
        var requireHttps = builder.Configuration.GetValue("Authentication:RequireHttps", !builder.Environment.IsDevelopment());
        var securePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
        builder.AddServerSessions();
        builder.Services.AddScoped<IUserDirectory, UserDirectory>();
        builder.Services.AddScoped<SessionEvents>();
        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-XSRF-TOKEN";
            options.Cookie.Name = "tracknet-antiforgery";
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = securePolicy;
        });
        builder.Services.AddScoped<ApiKeys>();
        builder.Services.AddAuthentication(options =>
        {
            options.DefaultScheme = CookieScheme;
            options.DefaultAuthenticateScheme = "TrackNet";
        })
        .AddPolicyScheme("TrackNet", null, options =>
            options.ForwardDefaultSelector = http => http.Request.Headers.ContainsKey(ApiKeyHandler.Header)
                ? ApiKeyHandler.SchemeName : CookieScheme)
        .AddScheme<AuthenticationSchemeOptions, ApiKeyHandler>(ApiKeyHandler.SchemeName, _ => { })
        .AddCookie(CookieScheme, options =>
        {
            options.Cookie.Name = builder.Configuration["Authentication:CookieName"] ?? "tracknet-session";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Lax;
            options.Cookie.SecurePolicy = securePolicy;
            options.ExpireTimeSpan = TimeSpan.FromHours(8);
            options.SlidingExpiration = false;
            options.EventsType = typeof(SessionEvents);
        });
        builder.Services.AddDbContext<IdentityDatabase>((services, options) => options.UseNpgsql(
            services.GetRequiredService<LegacyDatabase>().Source
                ?? throw new InvalidOperationException("ConnectionStrings:tracknet is not configured.")));
        builder.Services.AddIdentityCore<LocalAccount>(options =>
        {
            options.Password.RequiredLength = 12;
            options.Password.RequireDigit = false;
            options.Password.RequireLowercase = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireNonAlphanumeric = false;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddUserStore<LocalIdentityStore>();
        builder.Services.AddScoped<IPasswordHasher<LocalAccount>, MigratedPasswordHasher>();
        builder.Services.AddScoped<LocalLogin>();
        builder.Services.AddScoped<UserImport>();
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            // Bound expensive password checks independently of proxy/IP configuration.
            options.AddConcurrencyLimiter("login", limiter => { limiter.PermitLimit = 2; limiter.QueueLimit = 0; });
        });
        builder.Services.AddAuthorization(options => options.FallbackPolicy = new AuthorizationPolicyBuilder()
            .RequireAuthenticatedUser().Build());
    }

    public static void MapTrackNetAuthentication(this WebApplication app)
    {
        app.MapGet("/api/auth/login", () => Results.Redirect("/login")).AllowAnonymous()
            .WithTags("Authentication").Produces(302);
        app.MapPost("/api/auth/login", async (HttpContext context, IAntiforgery antiforgery, LocalLogin login) =>
        {
            context.Response.Headers.CacheControl = "no-store";
            try { await antiforgery.ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            LoginRequest? input;
            try { input = await context.Request.ReadFromJsonAsync<LoginRequest>(context.RequestAborted); }
            catch (System.Text.Json.JsonException) { return Results.BadRequest(); }
            if (input is null || string.IsNullOrEmpty(input.Username) || input.Username.Length > 256
                || string.IsNullOrEmpty(input.Password) || input.Password.Length > 1024)
                return Results.Unauthorized();
            var principal = await login.Authenticate(input, context.RequestAborted);
            if (principal is null) return Results.Unauthorized();
            await context.SignInAsync(CookieScheme, principal, new AuthenticationProperties { IsPersistent = false });
            return Results.NoContent();
        }).AllowAnonymous().RequireRateLimiting("login")
            .WithTags("Authentication").Produces(204).Accepts<LoginRequest>("application/json").Produces(429);
        app.MapGet("/api/auth/me", async (HttpContext context) =>
        {
            var user = context.Items[typeof(CurrentUser)] as CurrentUser ?? await ResolveUser(context.User, context);
            context.Response.Headers.CacheControl = "no-store";
            return user is null ? Results.Unauthorized() : Results.Ok(user);
        })
            .AllowApiKeys().WithTags("Authentication").Produces<CurrentUser>();

        var csrfCookie = app.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<AntiforgeryOptions>>().Value.Cookie;
        app.MapGet("/api/auth/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var tokens = antiforgery.GetAndStoreTokens(context);
            context.Response.Cookies.Append("XSRF-TOKEN", tokens.RequestToken!, new CookieOptions
            {
                HttpOnly = false, SameSite = SameSiteMode.Strict, Path = "/",
                Secure = csrfCookie.SecurePolicy == CookieSecurePolicy.Always || context.Request.IsHttps
            });
            context.Response.Headers.CacheControl = "no-store";
            return Results.NoContent();
        }).AllowAnonymous()
            .WithTags("Authentication").Produces(204);

        app.MapPost("/api/auth/logout", async (HttpContext context, IAntiforgery antiforgery) =>
        {
            try { await antiforgery.ValidateRequestAsync(context); }
            catch (AntiforgeryValidationException) { return Results.BadRequest(); }
            // Remove the server-side ticket and redirect the browser to the local login form.
            return Results.SignOut(new AuthenticationProperties { RedirectUri = "/login?loggedOut=1" }, [CookieScheme]);
        })
            .WithTags("Authentication").Produces(302);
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
