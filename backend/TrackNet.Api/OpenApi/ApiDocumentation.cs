using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.Extensions.Options;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using TrackNet.Api.Authentication;

namespace TrackNet.Api;

internal static class ApiDocumentation
{
    private const string Excel = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    private const string Title = "VITEX TRACKNET API Documentation";
    private const string Session = "TrackNetSession";
    private const string DocumentPath = "/api/openapi/{documentName}.json";

    public static void AddApiDocumentation(this IServiceCollection services)
    {
        RegisterDocument(services, "v1");
        RegisterDocument(services, "scalar");
    }

    private static void RegisterDocument(IServiceCollection services, string name)
    {
        services.AddOpenApi(name, options =>
        {
            options.ShouldInclude = api => api.RelativePath?.StartsWith("api/", StringComparison.Ordinal) == true;
            options.AddDocumentTransformer((document, context, _) =>
            {
                document.Info.Title = Title;
                // Resolve against the browser origin, including the public proxy or SSH tunnel port.
                document.Servers = [new OpenApiServer { Url = "/" }];
                document.Info.Description = MarkdownReference.Overview;
                foreach (var (path, item) in document.Paths)
                {
                    if (item.Operations is null) continue;
                    foreach (var (method, operation) in item.Operations)
                    {
                        if (!MarkdownReference.Operations.TryGetValue($"{method} {path}", out var entry)) continue;
                        operation.Summary = entry.Summary;
                        operation.Description = entry.Description + operation.Description;
                    }
                }
                document.Components ??= new();
                document.Components.SecuritySchemes = new Dictionary<string, IOpenApiSecurityScheme>
                {
                    [ApiKeyHandler.SchemeName] = new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Header, Name = ApiKeyHandler.Header,
                        Description = "Paste the full tn_live_ key without a Bearer prefix. A supplied key takes precedence over cookies."
                    }
                };
                if (name == "v1")
                {
                    var cookie = context.ApplicationServices.GetRequiredService<IOptionsMonitor<CookieAuthenticationOptions>>()
                        .Get(AuthenticationExtensions.CookieScheme).Cookie.Name!;
                    document.Components.SecuritySchemes[Session] = new OpenApiSecurityScheme
                    {
                        Type = SecuritySchemeType.ApiKey, In = ParameterLocation.Cookie, Name = cookie,
                        Description = "ASP.NET Core Identity session for TrackNet clients."
                    };
                }
                return Task.CompletedTask;
            });
            options.AddOperationTransformer(DescribeOperation);
        });
    }

    public static void MapApiDocumentation(this WebApplication app)
    {
        app.MapOpenApi(DocumentPath).AllowAnonymous().ExcludeFromDescription();
        app.MapGet("/api/docs-config.js", () => Results.Text(ScalarConfig, "text/javascript"))
            .AllowAnonymous().ExcludeFromDescription();
        app.MapScalarApiReference("/api/docs", options => options.WithTitle(Title)
            .HideClientButton().DisableDefaultFonts()
            .WithOpenApiRoutePattern("/api/openapi/scalar.json")
            .WithJavaScriptConfiguration("/api/docs-config.js")
            .AddPreferredSecuritySchemes(ApiKeyHandler.SchemeName))
            .AllowAnonymous().ExcludeFromDescription();
    }

    private static Task DescribeOperation(OpenApiOperation operation, OpenApiOperationTransformerContext context, CancellationToken ct)
    {
        var api = context.Description;
        var metadata = api.ActionDescriptor.EndpointMetadata;
        var path = api.RelativePath!.TrimEnd('/');
        var write = api.HttpMethod is "POST" or "PUT" or "DELETE";
        var login = path == "api/auth/login" && write;
        var protectedRoute = !metadata.OfType<IAllowAnonymous>().Any();
        var acceptsKey = metadata.OfType<ApiKeyAllowed>().Any();
        operation.Responses ??= new();
        if (operation.Responses.TryGetValue("200", out var success) && success is OpenApiResponse ok)
        {
            if (path.StartsWith("api/reports/") || path.EndsWith("/file"))
                (ok.Content ??= new Dictionary<string, IOpenApiMediaType>())[Excel] = Binary();
            if (path.EndsWith("/photo"))
                ok.Content = new Dictionary<string, IOpenApiMediaType> { ["image/png"] = Binary(), ["image/jpeg"] = Binary() };
            if (path.StartsWith("api/monitoring/tiles/"))
                ok.Content = new Dictionary<string, IOpenApiMediaType> { ["image/png"] = Binary() };
            if (path.EndsWith("/trace/events"))
                ok.Content = new Dictionary<string, IOpenApiMediaType>
                {
                    ["text/event-stream"] = new OpenApiMediaType { Schema = new OpenApiSchema { Type = JsonSchemaType.String } }
                };
        }
        static OpenApiMediaType Binary() => new() { Schema = new OpenApiSchema { Type = JsonSchemaType.String, Format = "binary" } };
        void Error(string code, string description) =>
            operation.Responses[code] = new OpenApiResponse { Description = description };

        var scalar = context.DocumentName == "scalar";
        if (scalar && !acceptsKey) operation.Description += "\n\nReference only. This operation is unavailable with API keys.";
        if (protectedRoute)
        {
            if (!scalar)
                operation.Security = [new OpenApiSecurityRequirement { [new OpenApiSecuritySchemeReference(Session, context.Document)] = [] }];
            if (acceptsKey)
            {
                (operation.Security ??= []).Add(new OpenApiSecurityRequirement
                    { [new OpenApiSecuritySchemeReference(ApiKeyHandler.SchemeName, context.Document)] = [] });
                if (write) operation.Description += scalar ? "\n\nUse a write-enabled API key." : "\n\nUse a write-enabled API key or a session with a CSRF token.";
            }
            Error("401", acceptsKey ? "Missing or invalid session or API key." : "Session missing, expired or revoked.");
            var policies = metadata.OfType<IAuthorizeData>().Select(a => a.Policy).Where(p => p != null).Distinct().ToArray();
            if (policies.Length > 0)
                operation.Description += "\n\nRequired permissions: " + string.Join(", ", policies) + ".";
            if (policies.Length > 0 || path.StartsWith("api/management/") || path == "api/catalog/search")
                Error("403", "Insufficient permissions for this operation.");
        }
        if (login) Error("401", "Credentials rejected or account unavailable.");
        if (path.Contains('{') || path == "api/vehicles")
            Error("404", "Resource not found or outside your visibility.");
        foreach (var parameter in operation.Parameters?.OfType<OpenApiParameter>() ?? [])
            parameter.Description = parameter.Name switch
            {
                "id" when path.StartsWith("api/report-jobs/") => "Job UUID supplied when creating the report.",
                "id" => "Resource ID. Use 0 only where the operation explicitly supports creation.",
                "keyId" => "Key UUID returned in the integration key list. Do not put the secret in this URL.",
                "catalog" => "Catalog ID from GET /api/catalogs.",
                "q" => "Search text, maximum 200 characters.",
                "groupId" => "Visible vehicle group ID. Omit to include all visible vehicles.",
                "from" => "First calendar date, inclusive (yyyy-MM-dd).",
                "to" => "Last calendar date, inclusive (yyyy-MM-dd). Maximum range is 31 days.",
                "fromTime" => "Start time (HH:mm). Defaults to 00:00.",
                "toTime" => "End time (HH:mm). Defaults to 23:59.",
                "at" or "time" => "Local timestamp without offset, e.g. 2026-01-15T09:30:00.",
                "vehicles" => "Comma-separated visible vehicle IDs, up to 50.",
                "zones" => "Comma-separated geozone IDs, up to 100.",
                "zoneId" => "Optional geozone ID to restrict the event list.",
                "sensor" => "Fuel sensor ID from the sensors list.",
                "minimumChangeLitres" => "Minimum fuel change in litres. Defaults to 20.",
                "view" => "combined (default), stops, daily or summary.",
                "format" => "json (default) or xlsx.",
                "offset" => "Rows to skip, from 0 (default) to 1000000.",
                _ => parameter.Description
            };
        if (write || operation.Parameters?.Count > 0)
            Error("400", write ? "Invalid input or CSRF token." : "Invalid path or query parameters.");
        if (write)
        {
            if (!scalar) Header("X-XSRF-TOKEN", "Required for cookie authentication. Copy XSRF-TOKEN from GET /api/auth/csrf.", !acceptsKey);
            if (api.HttpMethod == "DELETE" && !path.EndsWith("/positions") &&
                !path.StartsWith("api/management/") && !path.StartsWith("api/report-jobs/"))
                Header("If-Match", "The opaque version from the latest read or deletion preview, sent unchanged.");
            if (api.HttpMethod is "POST" or "PUT") Error("413", "Request body exceeds the configured size limit.");
            if (!path.StartsWith("api/auth/") && !path.StartsWith("api/routing/") && !path.StartsWith("api/geocoding/"))
                Error("409", "Conflicting data, stale version or expired confirmation. Reload before retrying.");
        }
        if (path.StartsWith("api/reports/") || path.EndsWith("history") || path.StartsWith("api/routing/"))
            Error("422", "Cannot process the selection. Check the inputs or reduce the requested range.");
        if (path.StartsWith("api/routing/") || path.StartsWith("api/geocoding/"))
        {
            Error("502", "Invalid or unavailable upstream response.");
            Error("503", "Map service not configured.");
            Error("504", "Map service timed out.");
        }
        return Task.CompletedTask;

        void Header(string name, string description, bool required = true) => (operation.Parameters ??= []).Add(new OpenApiParameter
        {
            Name = name, Description = description, In = ParameterLocation.Header,
            Required = required, Schema = new OpenApiSchema { Type = JsonSchemaType.String }
        });
    }

    private const string ScalarConfig = """
        export default {
          servers: [{ url: location.origin }],
          persistAuth: false,
          async customFetch(input, init) {
            const request = new Request(input, init);
            const url = new URL(request.url);
            if (url.origin !== location.origin || !url.pathname.startsWith('/api/'))
              throw new Error('Only same-origin TrackNet API requests are allowed.');
            const schema = request.method === 'GET' && url.pathname === '/api/openapi/scalar.json';
            if (!schema && !request.headers.get('X-API-Key')?.trim())
              throw new Error('Enter a TrackNet API key in Authentication to test requests.');
            if (schema) request.headers.delete('X-API-Key');
            request.headers.delete('X-XSRF-TOKEN');
            request.headers.delete('Authorization');
            return fetch(request, { credentials: 'omit', redirect: 'error', mode: 'same-origin' });
          }
        };
        """;
}
