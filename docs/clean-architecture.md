# Clean Architecture in this module

This module follows [Ardalis Clean Architecture](https://github.com/ardalis/CleanArchitecture), adapted to what a
ModularBlazor runtime module is: an assembly set that the host loads into a collectible load context, maps under
`/api/impersonation`, and can unload again. The layout comes from the platform's Content module.

## The layers

```
src/
  WebApi.Modules.Impersonation.Core/            Core       (ModuleLayer Domain)
    SessionAggregate/                        ImpersonationSession: start, end, the notice; its specifications
    AuditAggregate/                          ActingAuditEntry: one write made while acting
    SettingsAggregate/                       ImpersonationSettings: the tenant's limits
  WebApi.Modules.Impersonation.UseCases/        UseCases   (ModuleLayer Application)
    ImpersonationPermissions.cs ImpersonationOptions.cs ResultExtensions.cs
    Behaviors/LoggingBehavior.cs             Mediator pipeline behaviour
    ImpersonationEvents.cs                   the notice work item and its events
    Rules/ImpersonationRules.cs              who may act as whom ("never higher")
    Sessions/ Candidates/ Notices/ Settings/ one file per feature: commands, queries, handlers, DTOs
    Identity/IIdentityTickets.cs             the identity service's ticket API, as the use cases need it
    Acting/ActingSessionSource.cs            the platform's IActingSessionSource: the host asks it on every acting request
  WebApi.Modules.Impersonation.Infrastructure/  Infrastructure
    Data/ImpersonationDbContext.cs              a TenantDbContext (schema "impersonation", tenant filter, domain events)
    Data/Config/Configurations.cs            one IEntityTypeConfiguration per entity
    Identity/IdentityTicketClient.cs         IIdentityTickets over the identity service (client credentials)
    Clock/SessionClock.cs                    a hosted service: ends expired sessions in every tenant
    Data/Migrations/<Provider>/              one migration set per database engine
    InfrastructureServiceExtensions.cs       AddInfrastructureServices()
  WebApi.Modules.Impersonation.Web/             Web: the entry assembly and composition root (ModuleLayer Module)
    ImpersonationModule.cs                      IRuntimeModule: manifest, permissions, settings, ConfigureServices
    Configurations/                          ServiceConfigs (all registrations), MediatorConfig
    ImpersonationRoutes.cs                      the only ICarterModule: the route table
    Endpoints/Endpoints.cs                   one endpoint class per route (REPR)
    Extensions/                              ResultExtensions (Result -> HTTP), ImpersonationProblemsFilter
tests/
  WebApi.Modules.Impersonation.UnitTests/       Core rules; UseCases handlers with NSubstitute
  WebApi.Modules.Impersonation.IntegrationTests/ the DbContext, mapping and specifications on SQLite
```

| Layer | Holds | Knows about |
| --- | --- | --- |
| Core | Aggregates and their rules (throwing `DomainException`), entity specifications | the platform's SharedKernel (`AggregateRoot`, `IRepository`) and Ardalis.Specification |
| UseCases | One folder per use case: a command or query and its handler, returning an `Ardalis.Result`; DTOs; permissions; settings | Core; the platform's contracts (`IAccessScopes`, `IGrantStore`); Mediator.Abstractions |
| Infrastructure | EF Core: the DbContext, mappings, migrations | Core; the platform's data layer (`TenantDbContext`, `EfRepository`) |
| Web | The module entry, registrations, routes, endpoints, HTTP mapping of results | everything above; ASP.NET Core, Carter, the Mediator source generator |

## Dependency rules

```
Core  <-  UseCases  <-  Web
  ^                      |
  +---  Infrastructure <-+
```

- Core references nothing of the module. UseCases references Core only. Infrastructure references Core only.
- Web references UseCases and Infrastructure and is the only place that wires them together (`ServiceConfigs`).
- UseCases never touches EF Core: handlers get `IRepository<T>` / `IReadRepository<T>` (the platform registers EF
  repositories for them) and query with specifications from Core.
- Endpoints contain no logic: bind the request, `ISender.Send` a command or query, map the `Result` to HTTP.
- Repositories save immediately (`AddAsync`, `UpdateAsync`, `DeleteAsync`); there is no unit of work. Domain events
  (raised with `Raise(...)` in an aggregate, handled by an `IDomainEventHandler<T>`) go through the platform's
  `TenantDbContext` dispatcher in the same save, not through the mediator.
- Failures a caller should see are `Result` statuses: `NotFound` (404), `Forbidden` (403), `Unauthorized` (401),
  `Conflict` (409), `Invalid` (400). A broken domain rule is a `DomainException`; `ImpersonationProblemsFilter` turns it,
  and EF concurrency conflicts, into 409 problems.
- Optimistic concurrency: an aggregate that callers edit carries a `Version` (a concurrency token); edits and deletes
  send back the version they read.

### Rules that come from the platform

- **No module type in a host-wide cache.** Do not inject `ILogger<T>` with a module type `T` (the host's logger
  factory caches by type): take `ILoggerFactory` and create the logger by name, as `LoggingBehavior` does. Register
  module services in `ConfigureServices` (the module's own container), never in the host's.
- **Host-shared packages are compile-only.** The Module SDK references WebApi.Contracts, SharedKernel, Data, EF Core,
  Ardalis.Specification and Carter with `ExcludeAssets=runtime`; the host provides them. Never ship a copy.
- **Private packages are fine when they keep no host-side state.** Mediator (source-generated: its handler table is
  code in the Web assembly) and Ardalis.Result are copied into the module output and unload with it. Avoid packages
  the host already ships (FluentValidation, for example): the module would share the host's copy and its caches.
- **Only the entry assembly is scanned.** The runtime maps the `ICarterModule` types of the assembly that holds the
  `IRuntimeModule`, which is Web, so endpoints live there.
- **Check that it unloads.** After the module has served requests, `POST /api/admin/modules/impersonation/unload` and
  then `GET /api/admin/modules/unloading` should come back empty within a few seconds.

## Adding a feature

The steps below use the template's original example (notes), which this module replaced; the same steps hold for
its sessions. A new action on notes, say "pin":

1. **Core**: the rule on the aggregate, `Note.Pin(now)`, throwing `DomainException` when not allowed. A new query
   shape is a specification in `NoteAggregate/Specifications`.
2. **UseCases**: a folder `Notes/Pin/` with `PinNoteCommand` (`ICommand<Result<NoteDto>>`) and `PinNoteHandler`.
   Add a permission to `ImpersonationPermissions` if it needs a new one.
3. **Web**: `Notes/Pin.cs`, an `IEndpoint` with a static `HandleAsync` that sends the command and returns
   `Results<Ok<T>, ProblemHttpResult>`; then one line in `ImpersonationRoutes`. Name it `Impersonation_PinNote`: generated
   clients take their method names from it.
4. **Infrastructure**, if the model changed: the mapping in `Data/Config`, then a migration for every provider (see
   the README) and `dotnet ef migrations has-pending-model-changes` per provider.
5. **Client**: export the OpenAPI document again (README, "Building") and build: `ImpersonationClient` gains
   `PinNoteAsync`. Use it from a page in `Module.Impersonation` (pages inherit `ImpersonationPageBase`: `Api`, `RunAsync`,
   readable errors).
6. **Tests**: the rule in `UnitTests/Core`, the handler in `UnitTests/UseCases`, a new mapping or specification in
   `IntegrationTests`.

A new aggregate gets its own `<Name>Aggregate` folder in Core, a resource folder in UseCases and in Web, a `DbSet`
and a configuration in Infrastructure, and a migration.

Handlers are found by the Mediator source generator at compile time; there is nothing to register. Services that
several handlers share are registered in `ServiceConfigs`.

## The template's example

The module was generated with a `Note` aggregate as the example; it was replaced by the sessions, the audit and the
settings, with one initial migration per provider (`InitialSessions`).
