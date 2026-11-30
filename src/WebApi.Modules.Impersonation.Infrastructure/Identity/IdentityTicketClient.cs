using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Ardalis.Result;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Identity;

namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Identity;

/// <summary>
/// The identity service's ticket client (settings section <c>Impersonation:Identity</c>). The client is
/// <c>webapi-impersonation</c>, which the identity service registers only when it has a secret: set the same secret here,
/// as a host override of the module's settings (<c>Impersonation:Identity:ClientSecret</c>), never in the repository.
/// </summary>
public sealed class IdentityTicketOptions
{
    /// <summary>The identity service; empty: the host's <c>Auth:Authority</c>.</summary>
    public string? Authority { get; set; }

    public string ClientId { get; set; } = "webapi-impersonation";

    public string? ClientSecret { get; set; }

    public TimeSpan Timeout { get; set; } = TimeSpan.FromSeconds(10);
}

/// <summary>
/// <see cref="IIdentityTickets"/> over <c>POST /api/service/impersonation/tickets</c>, with a client-credentials token of
/// scope <c>identity.impersonate</c>, cached until shortly before it expires. A module singleton: disposed (with its
/// HttpClient) when the module is unloaded.
/// </summary>
public sealed class IdentityTicketClient : IIdentityTickets, IDisposable
{
    public const string Scope = "identity.impersonate";
    private const string TicketsPath = "api/service/impersonation/tickets";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IdentityTicketOptions _options;
    private readonly ILogger _log;
    private readonly HttpClient? _http;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _tokenGate = new(1, 1);
    private (string Value, DateTimeOffset Until)? _token;

    public IdentityTicketClient(IOptions<IdentityTicketOptions> options, IConfiguration configuration, ILoggerFactory loggers, TimeProvider clock)
        : this(options, configuration, loggers, clock, handler: null) { }

    /// <summary>For tests: the HTTP handler to send with.</summary>
    public IdentityTicketClient(IOptions<IdentityTicketOptions> options, IConfiguration configuration, ILoggerFactory loggers, TimeProvider clock,
        HttpMessageHandler? handler)
    {
        _options = options.Value;
        _log = loggers.CreateLogger("soft.square.net.WebApi.Modules.Impersonation.Identity");
        _clock = clock;
        var authority = string.IsNullOrWhiteSpace(_options.Authority) ? configuration["Auth:Authority"] : _options.Authority;
        if (Uri.TryCreate(authority, UriKind.Absolute, out var baseUri))
        {
            if (!baseUri.AbsoluteUri.EndsWith('/')) baseUri = new Uri(baseUri.AbsoluteUri + "/");
            _http = handler is null ? new HttpClient() : new HttpClient(handler, disposeHandler: false);
            _http.BaseAddress = baseUri;
            _http.Timeout = _options.Timeout;
        }
    }

    /// <summary>Why the module can not ask for tickets, or null when it is configured.</summary>
    public string? Misconfiguration =>
        _http is null ? "Impersonation:Identity:Authority (or the host's Auth:Authority) is not an absolute URL."
        : string.IsNullOrWhiteSpace(_options.ClientSecret) ? "Impersonation:Identity:ClientSecret is not set (a host override of the impersonation module's settings)."
        : null;

    public async Task<Result<IdentityTicket>> IssueAsync(IdentityTicketRequest request, CancellationToken ct)
    {
        if (Misconfiguration is { } problem)
        {
            _log.LogError("Impersonation tickets are not available: {Problem}", problem);
            return Result<IdentityTicket>.Unavailable("Impersonation is not set up on this server (the identity client has no secret).");
        }

        for (var attempt = 0; ; attempt++)
        {
            var token = await TokenAsync(ct);
            if (!token.IsSuccess) return token.Map(_ => default(IdentityTicket)!);

            using var message = new HttpRequestMessage(HttpMethod.Post, TicketsPath) { Content = JsonContent.Create(request, options: Json) };
            message.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
            HttpResponseMessage response;
            try { response = await _http!.SendAsync(message, ct); }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                _log.LogWarning(e, "The identity service could not be reached for an impersonation ticket.");
                return Result<IdentityTicket>.Unavailable("The identity service could not be reached. Try again.");
            }

            using (response)
            {
                if (response.IsSuccessStatusCode)
                    return await response.Content.ReadFromJsonAsync<IdentityTicket>(Json, ct) is { Ticket.Length: > 0 } issued
                        ? issued
                        : Result<IdentityTicket>.Unavailable("The identity service sent no ticket.");

                // A token it no longer takes (keys rotated, client registered again): a new one, once.
                if (response.StatusCode == HttpStatusCode.Unauthorized && attempt == 0)
                {
                    _token = null;
                    continue;
                }
                if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    _log.LogError("The identity service did not accept the {Client} client's token for tickets ({Status}).", _options.ClientId, (int)response.StatusCode);
                    return Result<IdentityTicket>.Unavailable("The identity service did not accept this server's impersonation client.");
                }
                if ((int)response.StatusCode >= 500)
                    return Result<IdentityTicket>.Unavailable($"The identity service answered {(int)response.StatusCode}. Try again.");

                // 400, 404, 409: the accounts do not allow it (locked, not a member, a platform admin, ...).
                var (error, detail) = await ProblemAsync(response, ct);
                _log.LogInformation("The identity service refused an impersonation ticket: {Error} {Detail}", error, detail);
                return Result<IdentityTicket>.Conflict(detail ?? $"The identity service refused ({error ?? ((int)response.StatusCode).ToString()}).");
            }
        }
    }

    private async Task<Result<string>> TokenAsync(CancellationToken ct)
    {
        if (_token is { } cached && cached.Until > _clock.GetUtcNow()) return cached.Value;
        await _tokenGate.WaitAsync(ct);
        try
        {
            if (_token is { } again && again.Until > _clock.GetUtcNow()) return again.Value;
            using var message = new HttpRequestMessage(HttpMethod.Post, "connect/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = _options.ClientId,
                    ["client_secret"] = _options.ClientSecret!,
                    ["scope"] = Scope,
                }),
            };
            HttpResponseMessage response;
            try { response = await _http!.SendAsync(message, ct); }
            catch (Exception e) when (e is HttpRequestException || (e is TaskCanceledException && !ct.IsCancellationRequested))
            {
                _log.LogWarning(e, "The identity service could not be reached for the impersonation client's token.");
                return Result<string>.Unavailable("The identity service could not be reached. Try again.");
            }
            using (response)
            {
                if (!response.IsSuccessStatusCode)
                {
                    _log.LogError("The identity service refused the {Client} client: {Status}", _options.ClientId, (int)response.StatusCode);
                    return Result<string>.Unavailable("The identity service refused this server's impersonation client (check its id and secret).");
                }
                var token = await response.Content.ReadFromJsonAsync<TokenResponse>(Json, ct);
                if (token is not { AccessToken.Length: > 0 }) return Result<string>.Unavailable("The identity service sent no token.");
                var lifetime = TimeSpan.FromSeconds(Math.Max(30, token.ExpiresIn));
                _token = (token.AccessToken, _clock.GetUtcNow() + lifetime - TimeSpan.FromSeconds(Math.Min(60, lifetime.TotalSeconds / 2)));
                return token.AccessToken;
            }
        }
        finally
        {
            _tokenGate.Release();
        }
    }

    private static async Task<(string? Error, string? Detail)> ProblemAsync(HttpResponseMessage response, CancellationToken ct)
    {
        try
        {
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return (null, null);
            return (Text(root, "error") ?? Text(root, "title"), Text(root, "detail") ?? Text(root, "message"));
        }
        catch (JsonException) { return (null, null); }
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String && value.GetString() is { Length: > 0 } text ? text : null;

    private sealed record TokenResponse(
        [property: JsonPropertyName("access_token")] string AccessToken,
        [property: JsonPropertyName("expires_in")] int ExpiresIn);

    public void Dispose()
    {
        _http?.Dispose();
        _tokenGate.Dispose();
    }
}
