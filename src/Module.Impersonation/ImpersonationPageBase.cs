using System.Text.Json;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.WebAssembly.Authentication;
using Microsoft.Extensions.Localization;
using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.Auth;
using soft.square.net.ModularBlazor.Abstractions.MudTail;
using soft.square.net.WebApi.Modules.Impersonation.Client;

namespace soft.square.net.Module.Impersonation;

/// <summary>
/// What every page of this module shares: the API client on the host's "WebApi" HttpClient (the gateway, with the
/// person's token), the host's identity switch, the texts (English keys, Arabic in i18n/ar.json), one-call-at-a-time
/// state and readable errors.
/// </summary>
public abstract class ImpersonationPageBase : ComponentBase, IDisposable
{
    [Inject] protected IHttpClientFactory HttpClients { get; set; } = default!;
    [Inject] protected IStringLocalizerFactory Texts { get; set; } = default!;
    [Inject] protected MudTailRuntime MudTail { get; set; } = default!;
    [Inject] protected NavigationManager Nav { get; set; } = default!;

    /// <summary>The host's identity switch (platform 1.0.0-preview.13): acting starts and ends there.</summary>
    [Inject] protected IIdentitySwitch Switch { get; set; } = default!;

    private IStringLocalizer? _l;

    /// <summary>The module's texts: <c>L["English text"]</c>.</summary>
    protected IStringLocalizer L => _l ??= Texts.Create(typeof(ImpersonationPageBase));

    private HttpClient? _http;
    private string? _tenant;

    /// <summary>
    /// The tenant the calls are for, sent as <c>X-Tenant</c>: set only for a person whose own token has no tenant (a
    /// platform administrator), else null and the token's tenant counts.
    /// </summary>
    protected string? Tenant
    {
        get => _tenant;
        set
        {
            var tenant = string.IsNullOrWhiteSpace(value) ? null : value.Trim();
            if (tenant == _tenant) return;
            _tenant = tenant;
            _http = null;
        }
    }

    /// <summary>The host's "WebApi" HttpClient: the gateway, with the person's token (and <see cref="Tenant"/>).</summary>
    protected HttpClient Http
    {
        get
        {
            if (_http is not null) return _http;
            _http = HttpClients.CreateClient(HttpClientNames.WebApi); // a new client each time: the header is this page's
            if (_tenant is not null) _http.DefaultRequestHeaders.Add(ImpersonationRoutes.TenantHeader, _tenant);
            return _http;
        }
    }

    /// <summary>The module's routes (/api/impersonation/...) reach the pool that runs the module through the gateway.</summary>
    protected ImpersonationClient Api => new(Http);

    protected bool Busy { get; private set; }
    protected string? Error { get; set; }

    protected override void OnInitialized() => Switch.Changed += OnSwitchChanged;

    private void OnSwitchChanged() => _ = InvokeAsync(StateHasChanged);

    public void Dispose()
    {
        Switch.Changed -= OnSwitchChanged;
        GC.SuppressFinalize(this);
    }

    /// <summary>Runs one API call: busy flag, error message and toast, and <paramref name="then"/> when it succeeded.</summary>
    protected async Task<bool> RunAsync(Func<Task> call, Func<Task>? then = null, bool toast = true)
    {
        Busy = true;
        Error = null;
        StateHasChanged();
        try
        {
            await call();
        }
        catch (AccessTokenNotAvailableException ex)
        {
            ex.Redirect(); // the session ended: sign in again and come back
            return false;
        }
        catch (Exception ex)
        {
            Error = Describe(ex);
            if (toast) await MudTail.ToastAsync(Error, "error");
            return false;
        }
        finally
        {
            Busy = false;
            StateHasChanged();
        }

        if (then is not null) await then();
        StateHasChanged();
        return true;
    }

    /// <summary>A failed call in words: the status's own meaning, with the server's explanation when it gave one.</summary>
    protected string Describe(Exception ex) => ex switch
    {
        ImpersonationApiException { StatusCode: 400 } api => ProblemDetail(api) ?? L["The values were not accepted."],
        ImpersonationApiException { StatusCode: 401 } => L["Your session was not accepted. Sign in again."],
        ImpersonationApiException { StatusCode: 403 } api => ProblemDetail(api) is { } detail
            ? L["You may not do this: {0}", detail]
            : L["Your account lacks the permission for this."],
        ImpersonationApiException { StatusCode: 404 } api => ProblemDetail(api) ?? L["Not found."],
        ImpersonationApiException { StatusCode: 409 } api => ProblemDetail(api) ?? L["Someone changed this meanwhile. Reload and try again."],
        ImpersonationApiException { StatusCode: 503 } api => ProblemDetail(api) ?? L["The server could not do this now. Try again."],
        ImpersonationApiException api => L["The request failed ({0}).", api.StatusCode],
        HttpRequestException => L["The server could not be reached."],
        _ => L["Something went wrong: {0}", ex.Message],
    };

    /// <summary>The "detail" of a problem-details response body, if it is one.</summary>
    private static string? ProblemDetail(ImpersonationApiException api)
    {
        if (string.IsNullOrWhiteSpace(api.Response) || !api.Response.TrimStart().StartsWith('{')) return null;
        try
        {
            using var json = JsonDocument.Parse(api.Response);
            return json.RootElement.TryGetProperty("detail", out var value) && value.GetString() is { Length: > 0 } text ? text : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>What a refused switch means, in words.</summary>
    protected string Describe(IdentitySwitchResult result) => result switch
    {
        IdentitySwitchResult.NotSignedIn => L["Your own sign-in is not available. Sign in again."],
        IdentitySwitchResult.SessionNotActive => L["The session is no longer active."],
        IdentitySwitchResult.ExchangeRefused => L["The identity service refused to act as this member."],
        _ => L["Acting could not start."],
    };

    /// <summary>Why a session ended, in words.</summary>
    protected string EndReason(string? reason) => reason switch
    {
        "returned" => L["Returned by the person acting"],
        "ended" => L["Ended by an administrator"],
        "expired" => L["Its time ran out"],
        "replaced" => L["Replaced by a newer session"],
        "refused" => L["Ended: the rules no longer allowed it"],
        _ => reason ?? "",
    };

    /// <summary>The start of a day picked in a date field, in the browser's time zone (null when none).</summary>
    protected static DateTimeOffset? DayStart(DateOnly? day) =>
        day is { } d ? new DateTimeOffset(d.ToDateTime(TimeOnly.MinValue, DateTimeKind.Local)) : null;

    /// <summary>The end of a picked day (the next day's start), so "to" includes the day itself.</summary>
    protected static DateTimeOffset? DayEnd(DateOnly? day) => DayStart(day?.AddDays(1));

    protected static string When(DateTimeOffset? at) => at?.ToLocalTime().ToString("yyyy-MM-dd HH:mm") ?? "";
}
