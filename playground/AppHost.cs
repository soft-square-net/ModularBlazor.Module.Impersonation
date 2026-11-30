// Impersonation playground: a small platform with this repo's module in it, for local development. Two loops:
//
//   dev (default, launch profile "dev"): the WebApi loads the module, and its client parts, straight from their build
//     output (Modules:Local and ClientModules:Local, Development only). Change code, rebuild, restart the "webapi" resource in the dashboard (or F5 again): the new
//     build is installed and active, with no packing or uploading.
//   install (launch profile "install"): the platform starts without the module, as in production. Every build zips
//     the module to playground/out/impersonation.zip and copies its client parts to playground/out/client; upload the zip on
//     the client's Host Modules page (http://localhost:5070, sign in as the dev platform admin) and activate it, then
//     the two dlls on the Client Modules page (the API client first). This runs the real install path before a release.
//
//   postgres ─► identity (5090)    tenant store + tenant databases + identity database, one server
//            └► webapi (5080)  ◄── blzwebclient (5070)
//
// The platform's projects build from the ModularBlazor.Platform checkout next to this repo (Impersonation.Playground.csproj).
// It uses the same ports as the platform's Hybird lab (the client and identity are registered for them), so stop the
// lab, and any other module's playground, first. Data stays in the Docker volume "impersonation-playground-data" and in
// playground/.data (the module catalogs).

using System.Reflection;
using Microsoft.Extensions.Configuration;

var builder = DistributedApplication.CreateBuilder(args);

var mode = (builder.Configuration["Playground:Mode"] ?? "dev").Trim().ToLowerInvariant();
if (mode is not ("dev" or "install"))
    throw new InvalidOperationException($"Playground:Mode '{mode}' is not supported: use dev or install.");

// Fixed by the platform: the identity service registers the client's callbacks on 5070 and the client calls the API on
// 5080 (the Hybird gateway's port; here the one WebApi answers on it directly).
const int IdentityPort = 5090;
const int WebApiPort = 5080;
const int ClientPort = 5070;
const string Issuer = "http://localhost:5090/";
const string ClientOrigin = "http://localhost:5070";

// One PostgreSQL server, named like the lab's ("tenant-data"): the tenant store, the identity database and the tenants'
// databases. In Development the platform seeds the tenants acme and globex on it.
var tenantData = builder.AddPostgres("tenant-data")
    .WithDataVolume("impersonation-playground-data")
    .WithPgAdmin();
var tenantStore = tenantData.AddDatabase("TenantStore", databaseName: "PlaygroundTenants");
var identityDb = tenantData.AddDatabase("identity-db", databaseName: "identity");

// Development settings of the identity service: dev accounts (admin@modular.local, ...) and the dev client secrets.
var identity = builder.AddProject<Projects.WebApi_Identity_Server>("identity", launchProfileName: null)
    .WithHttpEndpoint(port: IdentityPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Identity__Issuer", Issuer)
    .WithReference(identityDb, connectionName: "identity").WaitFor(identityDb)
    .WithHttpHealthCheck("/health");

var data = Metadata("PlaygroundData");
var catalog = Path.Combine(data, mode == "dev" ? "modules" : "modules-install");
// The client-modules core module keeps its catalog in a folder relative to the WebApi, i.e. inside the platform
// checkout; keep the playground's in playground/.data instead (a host override, Modules:Settings:{id}:{key}).
var clientCatalog = Path.Combine(data, mode == "dev" ? "client-modules" : "client-modules-install");
var webApi = builder.AddProject<Projects.WebApi>("webapi", launchProfileName: null)
    .WithHttpEndpoint(port: WebApiPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WithEnvironment("Modules__Pool", "playground")
    .WithEnvironment("Modules__Role", "Api")
    // Every module the platform ships plus this one; the catalog lives in this repo, not in the platform checkout.
    .WithEnvironment("Modules__Path", catalog)
    .WithEnvironment("Modules__Settings__client-modules__ClientModules__Path", clientCatalog)
    .WithReference(tenantStore).WaitFor(tenantStore)
    .WithEnvironment("DatabaseServers__TenantStore__Provider", "PostgreSql")
    .WithReference(tenantData)
    .WithEnvironment("DatabaseServers__tenant-data__Provider", "PostgreSql")
    .WithEnvironment("Auth__Authority", Issuer)
    .WithEnvironment("Auth__Audience", "modular-webapi")
    .WithEnvironment("Cors__AllowedOrigins__0", ClientOrigin)
    // Development only (Access:DevGrants): the module's permissions for the dev accounts of tenant acme, written as
    // ordinary grants (source "dev") the first time each one calls the API there.
    .WithEnvironment("Access__DevGrants__0__Tenant", "acme")
    .WithEnvironment("Access__DevGrants__0__Email", "acme-admin@modular.local")
    // acme-admin may act; editor holds a right acme-admin also holds, so acme-admin may act as editor, never the other
    // way round (the "never higher" rule).
    .WithEnvironment("Access__DevGrants__0__Permissions__0", "impersonation.*")
    .WithEnvironment("Access__DevGrants__0__Permissions__1", "menus.manage")
    .WithEnvironment("Access__DevGrants__0__Permissions__2", "branding.manage")
    // The user picker (platform 1.0.0-preview.15) shows email addresses only to holders of users.email.read, through the
    // WebApi's members client; acme-admin holds it here, so the Audit page's person fields show them (not while acting:
    // the permission is blocked then).
    .WithEnvironment("Access__DevGrants__0__Permissions__3", "users.email.read")
    .WithEnvironment("Access__DevGrants__1__Tenant", "acme")
    .WithEnvironment("Access__DevGrants__1__Email", "editor@modular.local")
    .WithEnvironment("Access__DevGrants__1__Permissions__0", "menus.manage")
    // The module's identity client secret: a host override, like any secret. Read from the identity service's own
    // Development settings (Identity:ImpersonationClient:ClientSecret), so no secret is written in this repo.
    .WithEnvironment("Modules__Settings__impersonation__Impersonation__Identity__ClientSecret", IdentityDevSetting("Identity:ImpersonationClient:ClientSecret"))
    // The WebApi's members client (the member search with email addresses), from the same Development settings.
    .WithEnvironment("Auth__Members__ClientSecret", IdentityDevSetting("Identity:MembersClient:ClientSecret"))
    .WaitFor(identity)
    .WithHttpHealthCheck("/health");
if (mode == "dev")
{
    // The server part from its build output (Modules:Local), and the client parts too (the client-modules module's
    // ClientModules:Local, set through a host override): every start installs what changed, the API client first.
    // Sign in on http://localhost:5070 as acme-admin@modular.local, open Act as (/impersonation) and act
    // as editor@modular.local.
    const string ClientLocal = "Modules__Settings__client-modules__ClientModules__Local__";
    webApi.WithEnvironment("Modules__Local__impersonation", Metadata("ModuleOutput"))
        .WithEnvironment(ClientLocal + "WebApi.Modules.Impersonation.Client", Metadata("ApiClientOutput"))
        .WithEnvironment(ClientLocal + "Module.Impersonation", Metadata("UiOutput"));
}

builder.AddProject<Projects.ModularBlazor_BlzWebClient>("blzwebclient", launchProfileName: null)
    .WithHttpEndpoint(port: ClientPort)
    .WithEnvironment("ASPNETCORE_ENVIRONMENT", "Development")
    .WaitFor(identity)
    .WaitFor(webApi);

if (mode == "install")
    Console.WriteLine($"Install loop: upload {Metadata("ModulePackage")} on {ClientOrigin}/host-modules and activate it, then the client parts (out/client, API client first) on {ClientOrigin}/client-modules.");

builder.Build().Run();

// A value of the identity service's appsettings.Development.json, in the platform checkout ("" when it has none).
static string IdentityDevSetting(string key)
{
    var file = Path.Combine(Path.GetDirectoryName(new Projects.WebApi_Identity_Server().ProjectPath)!, "appsettings.Development.json");
    if (!File.Exists(file)) return "";
    return new ConfigurationBuilder().AddJsonFile(file).Build()[key] ?? "";
}

// Paths the project file computes (AssemblyMetadata in Impersonation.Playground.csproj).
static string Metadata(string key) =>
    Assembly.GetEntryAssembly()!.GetCustomAttributes<AssemblyMetadataAttribute>().First(a => a.Key == key).Value!;
