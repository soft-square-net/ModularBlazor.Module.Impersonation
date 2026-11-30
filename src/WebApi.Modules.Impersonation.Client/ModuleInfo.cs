using soft.square.net.ModularBlazor.Abstractions;

// The Impersonation API client as a hidden client module (catalog id "WebApi.Modules.Impersonation.Client"): no pages, no menu
// entry; it is loaded when a module that lists it in Dependencies is, and those modules resolve its types from it.
[assembly: ClientModule(Name = "Impersonation API client", Hidden = true)]
