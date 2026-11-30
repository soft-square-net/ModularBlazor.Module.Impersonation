using soft.square.net.ModularBlazor.Abstractions;
using soft.square.net.ModularBlazor.Abstractions.Shell;
using soft.square.net.Module.Impersonation.Components;

// Default settings of this client module: read by the WebApi's client-modules core module when the file is uploaded.
// Open to every signed-in user: the notice page is for anyone who was acted as. What each one may do is decided by the
// API (impersonation.* in the tenant, or the platform permission), and the pages show its answer.
[assembly: ClientModule(Name = "Impersonation", Layout = "default", RoutePrefixes = new[] { "impersonation" },
    Dependencies = new[] { "WebApi.Modules.Impersonation.Client" }, Styles = new[] { "impersonation.css" })]

// The menu (shown before the module is downloaded): one group, each link for those whose permissions its page needs.
// A group with no link the person may see is not shown.
[assembly: MenuGroup("impersonation", "Impersonation", Icon = "supervisor_account", Order = 90)]
[assembly: MenuLink("act-as", "Act as…", "impersonation", Parent = "impersonation", Icon = "supervisor_account", Order = 10,
    Permissions = new[] { "impersonation.use", "platform.impersonate" })]
[assembly: MenuLink("sessions", "Sessions", "impersonation/sessions", Parent = "impersonation", Icon = "history", Order = 20,
    Permissions = new[] { "impersonation.audit.read", "impersonation.manage" })]
[assembly: MenuLink("audit", "Audit log", "impersonation/audit", Parent = "impersonation", Icon = "fact_check", Order = 30,
    Permissions = new[] { "impersonation.audit.read", "impersonation.manage" })]
[assembly: MenuLink("settings", "Settings", "impersonation/settings", Parent = "impersonation", Icon = "tune", Order = 40,
    Permissions = new[] { "impersonation.manage", "platform.tenants.manage" })]

// "Act as…" in the top bar once the module is loaded.
[assembly: HeaderAction("act-as", "Act as…", typeof(ActAsButton), Icon = "user-round-cog", Order = 80,
    Permissions = new[] { "impersonation.use", "platform.impersonate" })]
