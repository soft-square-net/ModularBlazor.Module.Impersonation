using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.Shell;
using soft.square.net.Module.Impersonation.Components;

// Default settings of this client module: read by the WebApi's client-modules core module when the file is uploaded.
// Open to every signed-in user: the notice page is for anyone who was acted as. What each one may do is decided by the
// API (impersonation.* in the tenant, or the platform permission), and the pages show its answer.
[assembly: ClientModule(Name = "Impersonation", Layout = "default", RoutePrefixes = new[] { "impersonation" },
    Dependencies = new[] { "WebApi.Modules.Impersonation.Client" }, Styles = new[] { "impersonation.css" })]

// "Act as…": in the menu (shown before the module is downloaded) and in the top bar once the module is loaded.
[assembly: MenuLink("act-as", "Act as…", "impersonation", Icon = "supervisor_account", Order = 90,
    Permissions = new[] { "impersonation.use", "platform.impersonate" })]
[assembly: HeaderAction("act-as", "Act as…", typeof(ActAsButton), Icon = "user-round-cog", Order = 80,
    Permissions = new[] { "impersonation.use", "platform.impersonate" })]
