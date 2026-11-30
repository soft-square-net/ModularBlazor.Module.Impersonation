using System.Net;
using System.Text;
using System.Text.Json;
using Ardalis.Result;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Identity;
using soft.square.net.WebApi.Modules.Impersonation.UseCases.Identity;

namespace soft.square.net.WebApi.Modules.Impersonation.IntegrationTests.Identity;

/// <summary>The identity service's ticket client against a fake service: the token, the ticket, and how refusals read.</summary>
public sealed class IdentityTicketClientTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    private static readonly IdentityTicketRequest Request = new("acme", "admin", "editor", "s-1", Now.AddMinutes(30));
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class FakeService(Func<HttpRequestMessage, string, HttpResponseMessage> answer) : HttpMessageHandler
    {
        public List<(string Path, string Body, string? Authorization)> Calls { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
            Calls.Add((request.RequestUri!.AbsolutePath, body, request.Headers.Authorization?.ToString()));
            return answer(request, body);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Token() => Json(HttpStatusCode.OK, new { access_token = "svc-token", expires_in = 300 });

    private static IdentityTicketClient Client(FakeService service, string? secret = "s3cret") =>
        new(Options.Create(new IdentityTicketOptions { Authority = "https://id.test", ClientSecret = secret }),
            new ConfigurationBuilder().Build(), NullLoggerFactory.Instance, TimeProvider.System, service);

    [Fact]
    public async Task AsksForAServiceTokenThenTheTicket()
    {
        var service = new FakeService((request, _) => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Token()
            : Json(HttpStatusCode.OK, new { ticket = "t-1", expiresAt = Now.AddSeconds(60), sessionExpiresAt = Now.AddMinutes(30) }));
        using var client = Client(service);

        var first = await client.IssueAsync(Request, Ct);
        var second = await client.IssueAsync(Request, Ct);

        first.IsSuccess.ShouldBeTrue();
        first.Value.Ticket.ShouldBe("t-1");
        second.IsSuccess.ShouldBeTrue();
        service.Calls.Count(c => c.Path == "/connect/token").ShouldBe(1); // the token is reused
        var token = service.Calls[0];
        token.Body.ShouldContain("grant_type=client_credentials");
        token.Body.ShouldContain("client_id=webapi-impersonation");
        token.Body.ShouldContain("scope=identity.impersonate");
        var ticket = service.Calls[1];
        ticket.Path.ShouldBe("/api/service/impersonation/tickets");
        ticket.Authorization.ShouldBe("Bearer svc-token");
        ticket.Body.ShouldContain("\"actorUserId\":\"admin\"");
        ticket.Body.ShouldContain("\"sessionId\":\"s-1\"");
    }

    [Fact]
    public async Task AnAccountRefusalIsAConflictWithTheServicesWords()
    {
        var service = new FakeService((request, _) => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Token()
            : Json(HttpStatusCode.Conflict, new { title = "target_locked", detail = "The member's account is locked.", error = "target_locked" }));
        using var client = Client(service);

        var result = await client.IssueAsync(Request, Ct);

        result.Status.ShouldBe(ResultStatus.Conflict);
        result.Errors.Single().ShouldBe("The member's account is locked.");
    }

    [Fact]
    public async Task ARejectedTokenIsReplacedOnce()
    {
        var tickets = 0;
        var service = new FakeService((request, _) =>
        {
            if (request.RequestUri!.AbsolutePath == "/connect/token") return Token();
            return ++tickets == 1 ? new HttpResponseMessage(HttpStatusCode.Unauthorized)
                : Json(HttpStatusCode.OK, new { ticket = "t-2", expiresAt = Now, sessionExpiresAt = Now });
        });
        using var client = Client(service);

        (await client.IssueAsync(Request, Ct)).Value.Ticket.ShouldBe("t-2");
        service.Calls.Count(c => c.Path == "/connect/token").ShouldBe(2);
    }

    [Fact]
    public async Task WithoutASecretOrWhenDownItIsUnavailable()
    {
        var service = new FakeService((_, _) => throw new HttpRequestException("refused"));

        using (var unset = Client(service, secret: null))
        {
            unset.Misconfiguration.ShouldNotBeNull();
            (await unset.IssueAsync(Request, Ct)).Status.ShouldBe(ResultStatus.Unavailable);
            service.Calls.ShouldBeEmpty();
        }
        using var down = Client(service);
        (await down.IssueAsync(Request, Ct)).Status.ShouldBe(ResultStatus.Unavailable);
    }

    [Fact]
    public async Task AClientTheServiceDoesNotAcceptIsUnavailableNotARefusal()
    {
        var service = new FakeService((request, _) => request.RequestUri!.AbsolutePath == "/connect/token"
            ? Json(HttpStatusCode.BadRequest, new { error = "invalid_client" })
            : throw new InvalidOperationException("no ticket call expected"));
        using var client = Client(service);

        (await client.IssueAsync(Request, Ct)).Status.ShouldBe(ResultStatus.Unavailable);
    }
}
