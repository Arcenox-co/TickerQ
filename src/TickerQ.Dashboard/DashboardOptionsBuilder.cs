using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.SignalR;
using TickerQ.Dashboard.Assistant;
using TickerQ.Dashboard.Authentication;
using TickerQ.Dashboard.Authentication.Schemes;

namespace TickerQ.Dashboard;

public class DashboardOptionsBuilder
{
    internal string BasePath { get; set; } = "/tickerq/dashboard";
    internal Action<CorsPolicyBuilder> CorsPolicyBuilder { get; set; }
    internal string BackendDomain { get; set; }
    internal string GroupName { get; set; }
    internal string Title { get; set; } = "TickerQ Dashboard";
    internal string EnvironmentName { get; set; } = string.Empty;
    internal string LogoUrl { get; set; }
    internal bool ReadOnly { get; set; }
    internal Func<HttpContext, bool>? ReadOnlyPredicate { get; set; }
    internal TimeZoneInfo DashboardTimeZone { get; set; }
    internal bool UseForwardedHeaders { get; set; }
    internal List<IPAddress> TrustedForwardedProxies { get; } = [];
    internal List<System.Net.IPNetwork> TrustedForwardedNetworks { get; } = [];
    internal List<string> AllowedOrigins { get; } = [];
    internal bool CustomCorsPolicyConfigured { get; set; }
    internal Action<ISignalRServerBuilder>? SignalRConfiguration { get; private set; }
    internal bool AnonymousDashboardAcknowledged { get; set; }
    internal AssistantOptionsBuilder? Assistant { get; set; }
    internal Func<HttpContext, bool>? IntegrationManagementPredicate { get; private set; }
    internal bool CanManageIntegrations(HttpContext context) => IntegrationManagementPredicate?.Invoke(context) == true;

    /// <summary>Explicit permission to manage integration destinations, secrets, alert rules and test delivery.</summary>
    public DashboardOptionsBuilder AllowIntegrationManagement(Func<HttpContext, bool> authorize)
    {
        IntegrationManagementPredicate = authorize ?? throw new ArgumentNullException(nameof(authorize));
        return this;
    }

    internal Func<HttpContext, bool>? ScriptManagementPredicate { get; private set; }
    internal bool CanManageScripts(HttpContext context) => ScriptManagementPredicate?.Invoke(context) == true;

    /// <summary>
    /// Explicit permission to write, test, publish, enable, delete dashboard scripts and to add or remove their
    /// libraries. Scripts run inside the application, so grant this to operators you would let deploy code. Without
    /// it every dashboard user can read scripts but nobody can change them.
    /// </summary>
    public DashboardOptionsBuilder AllowScriptManagement(Func<HttpContext, bool> authorize)
    {
        ScriptManagementPredicate = authorize ?? throw new ArgumentNullException(nameof(authorize));
        return this;
    }


    /// <summary>
    /// Effective read-only decision for one request: the global flag wins,
    /// otherwise the per-request predicate (role/claim-based) is consulted.
    /// Used by both the runtime config (drives the SPA's UI) and the write-
    /// endpoint guard (server-side 403) so the two can never disagree.
    /// </summary>
    internal bool IsReadOnlyFor(HttpContext context)
        => ReadOnly || (ReadOnlyPredicate?.Invoke(context) ?? false);

    // Clean authentication system
    internal AuthConfig Auth { get; set; } = new();

    // Custom Middleware Integration
    public Action<IApplicationBuilder> CustomMiddleware { get; set; }
    public Action<IApplicationBuilder> PreDashboardMiddleware { get; set; }
    public Action<IApplicationBuilder> PostDashboardMiddleware { get; set; }

    internal JsonSerializerOptions DashboardJsonOptions { get; set; }

    /// <summary>Tracks whether dashboard middleware has been applied to prevent double registration.</summary>
    internal bool MiddlewareApplied { get; set; }

    public void SetCorsPolicy(Action<CorsPolicyBuilder> corsPolicyBuilder)
    {
        CorsPolicyBuilder = corsPolicyBuilder ?? throw new ArgumentNullException(nameof(corsPolicyBuilder));
        CustomCorsPolicyConfigured = true;
    }

    /// <summary>Allow exact browser origins for credentialed split-origin dashboard access.</summary>
    public DashboardOptionsBuilder AllowOrigins(params string[] origins)
    {
        if (origins == null || origins.Length == 0)
            throw new ArgumentException("At least one origin is required.", nameof(origins));

        foreach (var origin in origins)
        {
            if (!Uri.TryCreate(origin, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps) ||
                uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
                throw new ArgumentException($"'{origin}' is not a valid HTTP(S) origin.", nameof(origins));

            var normalized = uri.GetLeftPart(UriPartial.Authority);
            if (!AllowedOrigins.Contains(normalized, StringComparer.OrdinalIgnoreCase))
                AllowedOrigins.Add(normalized);
        }
        return this;
    }

    /// <summary>
    /// Configure the SignalR server used by the dashboard. Use this hook to add
    /// a scale-out provider when the application runs on more than one replica,
    /// for example <c>AddStackExchangeRedis</c> or <c>AddAzureSignalR</c>.
    /// </summary>
    /// <remarks>
    /// The corresponding SignalR provider package must be referenced by the
    /// host application. SignalR server registration is application-wide, so
    /// this configuration also applies to other hubs in the same host. A Redis
    /// backplane also requires load-balancer session
    /// affinity unless every client is forced to WebSockets with negotiation
    /// disabled; the TickerQ dashboard keeps transport fallback enabled.
    /// </remarks>
    public DashboardOptionsBuilder ConfigureSignalR(Action<ISignalRServerBuilder> configure)
    {
        SignalRConfiguration = configure ?? throw new ArgumentNullException(nameof(configure));
        return this;
    }

    public void SetBasePath(string basePath)
        => BasePath = basePath;

    public void SetBackendDomain(string backendDomain)
    {
        if (string.IsNullOrWhiteSpace(backendDomain)) { BackendDomain = string.Empty; return; }
        if (!Uri.TryCreate(backendDomain.Trim(), UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || !string.IsNullOrEmpty(uri.UserInfo) ||
            uri.AbsolutePath != "/" || !string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
            throw new ArgumentException("Backend domain must be an HTTP(S) origin without credentials, a path, query or fragment.", nameof(backendDomain));
        BackendDomain = uri.GetLeftPart(UriPartial.Authority);
    }

    /// <summary>Set OpenAPI group name for dashboard endpoints</summary>
    public void SetGroupName(string groupName)
        => GroupName = groupName;

    /// <summary>Brand the dashboard with a custom title (browser tab + top bar).</summary>
    public DashboardOptionsBuilder SetTitle(string title)
    {
        Title = title;
        return this;
    }

    /// <summary>
    /// Set the human-facing deployment environment shown on the sign-in page and dashboard shell,
    /// for example <c>Development</c>, <c>Staging</c>, or <c>Production</c>.
    /// This label does not affect job or storage isolation; use the application namespace for that.
    /// </summary>
    public DashboardOptionsBuilder SetEnvironmentName(string environmentName)
    {
        var value = environmentName?.Trim();
        if (string.IsNullOrWhiteSpace(value) || value.Length > 100)
            throw new ArgumentException("Environment name must contain between 1 and 100 characters.", nameof(environmentName));

        EnvironmentName = value;
        return this;
    }

    /// <summary>Show a custom logo in the dashboard shell. Absolute URL or a path the browser can reach.</summary>
    public DashboardOptionsBuilder SetLogoUrl(string logoUrl)
    {
        LogoUrl = logoUrl;
        return this;
    }

    /// <summary>
    /// Observability-only mode: the SPA hides every create/edit/pause/delete
    /// affordance AND the server rejects all mutation endpoints with 403, so
    /// the guarantee holds even for hand-crafted requests.
    /// </summary>
    public DashboardOptionsBuilder SetReadOnly(bool readOnly = true)
    {
        ReadOnly = readOnly;
        return this;
    }

    /// <summary>
    /// Per-user read-only mode: the predicate runs on every request and
    /// decides whether THIS user is a viewer. Return true → read-only
    /// (mutation UI hidden, write endpoints answer 403); false → full access.
    /// </summary>
    /// <remarks>
    /// Designed for Host mode, where <see cref="HttpContext.User"/> carries
    /// the host app's identity — e.g.
    /// <c>SetReadOnly(ctx =&gt; !ctx.User.IsInRole("ops"))</c> gives every
    /// authenticated user a live view while only "ops" members can mutate.
    /// With the dashboard's own login schemes, <c>HttpContext.User</c> is not
    /// populated — key off <c>ctx.Items["auth.username"]</c> instead.
    /// </remarks>
    public DashboardOptionsBuilder SetReadOnly(Func<HttpContext, bool> readOnlyWhen)
    {
        ReadOnlyPredicate = readOnlyWhen;
        return this;
    }

    /// <summary>Default rendering time zone for the SPA. Users can still override it in the UI.</summary>
    public DashboardOptionsBuilder SetTimeZone(TimeZoneInfo timeZone)
    {
        DashboardTimeZone = timeZone;
        return this;
    }

    /// <summary>
    /// Honour <c>X-Forwarded-Proto</c> / <c>X-Forwarded-Host</c> / <c>X-Forwarded-For</c>
    /// inside the dashboard branch for reverse-proxy deployments (nginx, Cloudflare,
    /// k8s ingress). Off by default — hosts that already call
    /// <c>UseForwardedHeaders()</c> upstream shouldn't double-apply it.
    /// </summary>
    public DashboardOptionsBuilder EnableForwardedHeaders(bool enabled = true)
    {
        UseForwardedHeaders = enabled;
        return this;
    }

    /// <summary>Trust forwarded headers only from this explicit reverse-proxy address.</summary>
    public DashboardOptionsBuilder TrustForwardedProxy(IPAddress proxy)
    {
        TrustedForwardedProxies.Add(proxy ?? throw new ArgumentNullException(nameof(proxy)));
        UseForwardedHeaders = true;
        return this;
    }

    /// <summary>Trust forwarded headers only from this explicit reverse-proxy network.</summary>
    public DashboardOptionsBuilder TrustForwardedNetwork(System.Net.IPNetwork network)
    {
        TrustedForwardedNetworks.Add(network);
        UseForwardedHeaders = true;
        return this;
    }

    /// <summary>
    /// Enable the AI assistant. The operator supplies a chat client
    /// (Anthropic, OpenAI, Azure, local Ollama, …) whose key stays on the
    /// server. When this is not called — or no chat client is configured —
    /// the assistant UI is never rendered and the endpoint isn't mapped.
    /// </summary>
    [RequiresDynamicCode("The dashboard AI assistant uses runtime tool discovery and is not supported by Native AOT.")]
    [RequiresUnreferencedCode("The dashboard AI assistant uses runtime tool discovery and is not trimming-safe.")]
    public DashboardOptionsBuilder AddAssistant(Action<AssistantOptionsBuilder> configure)
    {
        if (!RuntimeFeature.IsDynamicCodeSupported)
            throw new PlatformNotSupportedException(
                "TickerQ Dashboard AI assistant requires dynamic code and cannot be enabled in a Native AOT application.");

        var builder = new AssistantOptionsBuilder();
        configure(builder);
        Assistant = builder;
        return this;
    }
    
    /// <summary>Explicitly acknowledge that all dashboard data and mutations are public.</summary>
    public DashboardOptionsBuilder AllowAnonymousDashboard()
    {
        Auth.Mode = AuthMode.None;
        AnonymousDashboardAcknowledged = true;
        return this;
    }

    /// <summary>Enable Basic Authentication with username/password</summary>
    public DashboardOptionsBuilder WithBasicAuth(string username, string password)
    {
        Auth.Mode = AuthMode.Basic;
        Auth.BasicCredentials = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));
        return this;
    }

    /// <summary>
    /// Enable Basic Authentication with an async credential validator —
    /// check the username/password against a database, cache, or identity
    /// provider instead of a fixed pair.
    /// </summary>
    public DashboardOptionsBuilder WithBasicAuth(Func<string, string, Task<bool>> validator)
    {
        Auth.Schemes.Add(new BasicAuthScheme { AsyncValidator = validator });
        return this;
    }

    /// <summary>Enable API Key authentication (sent as Bearer token)</summary>
    public DashboardOptionsBuilder WithApiKey(string apiKey)
    {
        Auth.Mode = AuthMode.ApiKey;
        Auth.ApiKey = apiKey;
        return this;
    }

    /// <summary>
    /// Enable API Key authentication read from a custom request header
    /// (e.g. <c>X-Api-Key</c>) instead of <c>Authorization: Bearer</c>.
    /// </summary>
    public DashboardOptionsBuilder WithApiKey(string apiKey, string headerName)
    {
        Auth.Schemes.Add(new ApiKeyAuthScheme { ApiKey = apiKey, HeaderName = headerName });
        return this;
    }
    
    /// <summary>Use the host application's existing authentication system</summary>
    /// <param name="policy">Optional authorization policy name to require (e.g., "AdminPolicy"). If null or empty, uses the default policy.</param>
    /// <param name="loginRedirectPath">
    /// Optional host-app login page (e.g. <c>/account/login</c>). When set,
    /// unauthenticated browser navigations to the dashboard are redirected
    /// there with <c>?returnUrl=…</c> so the user can sign in on the host app
    /// and land back on the dashboard. API/fetch clients still get plain 401s.
    /// </param>
    /// <param name="logoutPath">
    /// Optional host-app logout endpoint (e.g. <c>/account/logout</c>). When set, the dashboard shows the
    /// signed-in user's Sign out button and sends the browser there; the host ends its own session.
    /// </param>
    public DashboardOptionsBuilder WithHostAuthentication(string? policy = null, string? loginRedirectPath = null,
        string? logoutPath = null)
    {
        Auth.Mode = AuthMode.Host;
        Auth.HostAuthorizationPolicy = policy;
        Auth.HostLoginRedirectPath = loginRedirectPath;
        Auth.HostLogoutPath = logoutPath;
        return this;
    }
    
    /// <summary>
    /// Chooses which claims of the host identity the dashboard shows as the signed-in user's name, in
    /// preference order, for example <c>UseUserNameClaim("name", "email")</c>. The first claim with a value
    /// wins; otherwise the identity's <c>Name</c> is shown. Host authentication only. The user id that keys
    /// per-user data such as assistant history is unaffected, so changing the displayed claim keeps it.
    /// </summary>
    public DashboardOptionsBuilder UseUserNameClaim(params string[] claimTypes)
    {
        if (claimTypes == null || claimTypes.Length == 0 || claimTypes.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Provide at least one non-empty claim type.", nameof(claimTypes));
        Auth.HostUserNameClaims = claimTypes.Select(claim => claim.Trim()).ToArray();
        return this;
    }

    /// <summary>Configure custom authentication with validation function</summary>
    public DashboardOptionsBuilder WithCustomAuth(Func<string, bool> validator)
    {
        Auth.Mode = AuthMode.Custom;
        Auth.CustomValidator = validator;
        return this;
    }

    /// <summary>
    /// Configure custom authentication with an async validator. Receives the
    /// full <see cref="Microsoft.AspNetCore.Http.HttpContext"/> so it can
    /// inspect headers/cookies and await a database or external service.
    /// </summary>
    public DashboardOptionsBuilder WithCustomAuth(Func<Microsoft.AspNetCore.Http.HttpContext, Task<bool>> validator)
    {
        Auth.Schemes.Add(new CustomAuthScheme { AsyncContextValidator = validator });
        return this;
    }

    /// <summary>
    /// Configure one or more authentication schemes. The dashboard tries
    /// them in registration order on every request and stops at the first
    /// match. Use this when you need to mix schemes (e.g. cookies for
    /// browsers + bearer tokens for scripts) — the older
    /// <c>WithBasicAuth</c> / <c>WithApiKey</c> / <c>WithHostAuthentication</c>
    /// / <c>WithCustomAuth</c> methods configure exactly one scheme and stay
    /// the simpler choice for single-mode setups.
    /// </summary>
    public DashboardOptionsBuilder WithAuthentication(Action<AuthSchemeBuilder> configure)
    {
        configure(new AuthSchemeBuilder(Auth));
        return this;
    }

    /// <summary>Validate the authentication configuration</summary>
    internal void Validate()
    {
        Auth.Validate();
        if (!Auth.IsEnabled && !AnonymousDashboardAcknowledged)
            throw new InvalidOperationException(
                "TickerQ Dashboard authentication is not configured. Call AllowAnonymousDashboard() " +
                "to explicitly acknowledge public exposure, or configure an authentication scheme.");
        if (!string.IsNullOrEmpty(BackendDomain) && AllowedOrigins.Count == 0 && !CustomCorsPolicyConfigured)
            throw new InvalidOperationException(
                "SetBackendDomain does not grant cross-origin trust. Call AllowOrigins() with exact browser origins.");
        if (UseForwardedHeaders && TrustedForwardedProxies.Count == 0 && TrustedForwardedNetworks.Count == 0)
            throw new InvalidOperationException(
                "EnableForwardedHeaders requires at least one TrustForwardedProxy() or TrustForwardedNetwork().");
    }
}
