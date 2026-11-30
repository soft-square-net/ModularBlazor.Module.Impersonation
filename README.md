# ModularBlazor.Module.Impersonation

Impersonation is a runtime module of the [ModularBlazor](https://github.com/soft-square-net/ModularBlazor.Platform)
platform. An admin can **act as another member** for a limited time, to see and do what that member sees and does.
It was generated from the `platform-module-ca` template (Ardalis Clean Architecture). It needs platform
**1.0.0-preview.15** or later.

The platform owns the parts that must hold whether or not this module is loaded:

- **The identity service** issues the token: a one-time ticket plus the token exchange. The token names the real
  person in `act` and the session in `imp_sid`, lasts 5 minutes and has no refresh token.
- **The WebApi host** checks every acting token against this module (`IActingSessionSource`). It refuses blocked
  permissions and records each write.
- **The client** holds the token in memory, shows the amber banner with "Return to me", and resumes after a reload.

This module owns the sessions, the "who may act as whom" rules, the audit rows, the member's notice and the picker.

## How it works

1. **Pick.** The admin opens **Act as…** (`/impersonation`). They choose a member, give a reason (required) and a length.
2. **Start.** `POST sessions` checks the rules and writes the session.
3. **Switch.** The client's identity switch asks `POST sessions/{id}/ticket`. The module checks the rules again and
   asks the identity service for a ticket. The browser exchanges that ticket, with the admin's own token, for a token
   as the member. It repeats this about every 5 minutes, and every time the rules are checked again.
4. **Act.** On every request with that token, the host asks this module whether the session is still active (cached
   15 s). After each write, the host hands the module the write to record (`audit` table).
5. **End.** A session ends in one of these ways:
   - "Return to me" (`POST sessions/{id}/end`);
   - a manager ends it;
   - a renewal finds that the rules no longer hold;
   - the clock: its time ran out (checked every minute).

   The member then gets a **notice** in My work: who acted as them, when, why, how it ended and how many writes were
   made. It is the work item `impersonation:notice:{session}`, and stays open until they read it.

### The rules

- **Who may act:**
  - `impersonation.use` in the tenant;
  - or the platform permission `platform.impersonate`, which a platform admin holds in any tenant;
  - never while acting already (no chaining).
- **Never higher.** A tenant actor must hold every permission the member holds **now**, in a scope that covers the
  member's (a tenant-wide grant covers every scope). Shift grants count while they run.
  - A platform admin is not held to this; their only limit is that the member has no platform role (checked by the
    identity service).
- **Protected members.** Nobody acts as a member who holds `impersonation.*` or `access.grants.manage`.
- **Accounts** (identity service): neither account is locked, the member is an Active member of the tenant, and the
  tenant's MFA rule applies to the admin's own sign-in.
- **Length.** The tenant has a usual length (30 min by default) and a longest one (60 min by default), and the hard
  cap is 60. One session per admin at a time: starting a new one ends the old one.
- **Blocked while acting** (by the host):
  - every platform permission;
  - every `impersonation.*` permission, so acting never starts, renews or manages a session;
  - whatever a module declares `BlockedWhileActing`.

## API (under `/api/impersonation`)

| Method and route | Permission | What it does |
| --- | --- | --- |
| `GET /candidates?search=` | `impersonation.use` or `platform.impersonate` | The members who hold rights now, each with the rules' answer and their permissions |
| `POST /sessions` `{ targetUserId, reason, minutes? }` | the same | Start a session: 201 with it |
| `GET /sessions/current` | signed in | The caller's running sessions |
| `POST /sessions/{id}/ticket` | the session's actor | `{ ticket, sessionExpiresAt }`; any 4xx means not active. A 403 has also ended the session |
| `POST /sessions/{id}/end` | its actor, or `impersonation.manage` | 204; 404 when already ended |
| `GET /sessions?search=&actorId=&targetUserId=&running=&from=&to=&page=&pageSize=` | `impersonation.audit.read` or `.manage` | The tenant's sessions, newest first, each with its number of writes |
| `POST /sessions/end-all` `{ actorId?, targetUserId? }` | `impersonation.manage` | End every running session (or an actor's, or a member's) and send the notices; the number ended |
| `GET /audit?sessionId=&actorId=&targetUserId=&path=&method=&from=&to=&page=&pageSize=` | `impersonation.audit.read` or `.manage` | The writes made while acting, newest first, with the session's names and reason |
| `GET /audit/export` (the same filters) | the same | The writes as CSV (UTF-8 with BOM), oldest first, at most 50 000 rows; `X-Audit-Truncated: true` when more matched |
| `GET /notices/{id}` | the member acted as | The notice |
| `POST /notices/{id}/read` | the member acted as | 204; closes it in My work |
| `GET /settings` | `impersonation.use`, `.manage`, `platform.impersonate` or `platform.tenants.manage` | The tenant's limits |
| `PUT /settings` `{ defaultMinutes, maxMinutes, version }` | `impersonation.manage` or `platform.tenants.manage` | Change them; 409 when stale |

The ticket and end routes are the host's fixed contract (`ImpersonationRoutes` in ModularBlazor.Abstractions). The
client always calls them with the admin's own token.

Pages are at most 200 rows. CSV cells that a spreadsheet would run as a formula (`=`, `+`, `-`, `@`) get a leading
apostrophe. The audit is never read while acting: every `impersonation.*` permission is blocked then.

## Pages

| Page | Who sees it in the menu | |
| --- | --- | --- |
| **Act as…** `/impersonation` | `impersonation.use`, `platform.impersonate` | The picker; resume or end your own session. A platform admin, whose sign-in has no tenant, first names the organisation: it is sent as `X-Tenant`, and to the host's switch |
| **Sessions** `/impersonation/sessions` | `impersonation.audit.read`, `.manage` | Every session, by person, state and day; end one or all (manage) |
| **Audit log** `/impersonation/audit` | the same | Every write, by session, person, route, method and day; Export CSV |
| **Settings** `/impersonation/settings` | `impersonation.manage`, `platform.tenants.manage` | The usual and the longest length |
| The notice `/impersonation/notices/{id}` | (from My work) | For the member who was acted as. Its My work title is in English and Arabic |

## Settings

| Key | Default | |
| --- | --- | --- |
| `Impersonation:Identity:ClientSecret` | (none) | **Required.** The secret of the identity client `webapi-impersonation`. Set it as a host override, never in a file: without it, no tickets (503) |
| `Impersonation:Identity:ClientId` | `webapi-impersonation` | |
| `Impersonation:Identity:Authority` | the host's `Auth:Authority` | The identity service, when it is reached on another address |
| `Impersonation:ClockInterval` | `00:01:00` | How often expired sessions are ended and their notices sent |
| `Impersonation:MaxCandidates` | `200` | The most members the picker lists |

On the identity service side, the client exists only when `Identity:ImpersonationClient:ClientSecret` is set there,
with the same value.

## Layout

```
src/WebApi.Modules.Impersonation.Core/             the aggregates: ImpersonationSession, ActingAuditEntry, ImpersonationSettings
src/WebApi.Modules.Impersonation.UseCases/         the rules (Rules/), sessions, candidates, notices, settings, the audit's lists and CSV (Audit/), and the host's session source (Acting/)
src/WebApi.Modules.Impersonation.Infrastructure/   ImpersonationDbContext and migrations, the audit reader, the identity ticket client, the session clock
src/WebApi.Modules.Impersonation.Web/              entry assembly: the manifest, the route table, the endpoints
src/openapi/impersonation.json                     the OpenAPI document, exported from Web
src/WebApi.Modules.Impersonation.Client/           the typed API client (NSwag): a hidden client module
src/Module.Impersonation/                          the Blazor client: Act as…, Sessions, Audit log, Settings, the notice page, the header action, Arabic
tests/         UnitTests (Core, UseCases; NSubstitute) and IntegrationTests (data on SQLite, the ticket client against a fake service)
playground/    Aspire AppHost: the platform (from a Platform checkout) with this module in it
```

## Building

```bash
dotnet build
```

```bash
dotnet test
```

The platform packages come from the soft-square-net GitHub Packages feed, which needs a token to restore even though
the packages are public: create a personal access token (classic) with `read:packages` and put it in the environment
as `GITHUB_PACKAGES_TOKEN` (`NuGet.Config` reads it). The platform version is pinned once, in `global.json`.

Tools that need the platform's source run from a checkout of
[ModularBlazor.Platform](https://github.com/soft-square-net/ModularBlazor.Platform). Add a migration for every
database provider after a model change:

```powershell
./src/WebApi/scripts/Add-Migration.ps1 -Project <this repo>/src/WebApi.Modules.Impersonation.Infrastructure -Name <Name> `
    -MigrationsDir Data/Migrations -Namespace soft.square.net.WebApi.Modules.Impersonation.Infrastructure.Data.Migrations
```

After an endpoint change, export the module's OpenAPI document again (the entry project is `Web`). The next build of
`WebApi.Modules.Impersonation.Client` regenerates the typed client from it (NSwag); commit both, so client changes show
up in review:

```powershell
./src/WebApi/scripts/Export-ModuleOpenApi.ps1 -Project <this repo>/src/WebApi.Modules.Impersonation.Web -ModuleId impersonation `
    -Output <this repo>/src/openapi/impersonation.json
```


## Installing

The server part is the build output of `WebApi.Modules.Impersonation.Web` (`bin/<Configuration>/net10.0`: every
layer plus the private Mediator and Ardalis.Result).

1. Zip it and upload it on the client's Host Modules page (`/host-modules`, as a platform admin).
2. Set the host override `Impersonation:Identity:ClientSecret`.
3. Activate the module. The tenant migrations run per tenant, and the routes are mapped under `/api/impersonation`.

Exactly one impersonation module may be loaded: the host refuses every acting token without one, and with two.

The client parts are two assemblies, uploaded on the client's Client Modules page (`/client-modules`), the API client
first:

- `soft.square.net.WebApi.Modules.Impersonation.Client.dll` (hidden);
- `soft.square.net.Module.Impersonation.dll` (the pages, the menu, the header action).

The playground builds all three for you: `playground/out/impersonation.zip` and `playground/out/client/`.

## Developing

`playground/` is a small Aspire AppHost: PostgreSQL, the identity service, one WebApi and the Blazor client, with this
module in it. It builds the platform from source, from a
[ModularBlazor.Platform](https://github.com/soft-square-net/ModularBlazor.Platform) checkout next to this repo, at
`v1.0.0-preview.15` or later:

```
<workspace>/Platform                  git clone https://github.com/soft-square-net/ModularBlazor.Platform Platform
<workspace>/Module.Impersonation      this repo
```

(another location: `--property:PlatformRoot=<path>/`). It uses the platform lab's ports (identity 5090, API 5080,
client 5070), so stop the lab and any other playground first.

```bash
dotnet run --project playground --launch-profile dev
```

| Profile | What it does |
| --- | --- |
| `dev` (default) | The WebApi loads the module straight from its build output (`Modules:Local`), and the client parts too (`ClientModules:Local`), Development only. Change code, rebuild, then restart the `webapi` resource |
| `install` | The platform starts without the module, as in production. Upload `playground/out/impersonation.zip` on http://localhost:5070/host-modules and activate it, then the two dlls in `playground/out/client/` on http://localhost:5070/client-modules, the API client first |

In Development the platform seeds the tenants `acme` and `globex`. Through `Access:DevGrants`:

- `acme-admin@modular.local` gets `impersonation.*`, `menus.manage` and `branding.manage`;
- `editor@modular.local` gets `menus.manage`.

So acme-admin may act as editor, and never the other way round.

The module's client secret is read at start from the identity service's own `appsettings.Development.json` in the
platform checkout, so this repo holds no secret. The dev passwords are in the same file.

To try it:

1. Sign in on http://localhost:5070 as `acme-admin@modular.local`.
2. Open **Act as…** and act as `editor@modular.local`.
3. Make a change, then press **Return to me**.
4. Sign in as the editor and read the notice in My work.

The API is browsable at http://localhost:5080/scalar.

Data stays in the Docker volume `impersonation-playground-data` and in `playground/.data`; delete both to start over.

## Branches

Trunk-based: `main` always builds an installable module; short-lived `feat/...` and `fix/...` branches; a release is
a tag such as `v1.2.0`.
