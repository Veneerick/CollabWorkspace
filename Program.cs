using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.EntityFrameworkCore;
using CollabWorkspace.Components;
using CollabWorkspace.Services;

var builder = WebApplication.CreateBuilder(args);

// Hosts like Render tell the app which port to listen on through PORT.
if (Environment.GetEnvironmentVariable("PORT") is { Length: > 0 } hostPort)
    builder.WebHost.UseUrls($"http://0.0.0.0:{hostPort}");

// Behind a reverse proxy (Caddy, nginx, a cloud load balancer) so https and the client address are seen correctly.
builder.Services.Configure<ForwardedHeadersOptions>(o =>
{
    o.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    o.KnownNetworks.Clear();
    o.KnownProxies.Clear();
});

builder.Services.AddRazorComponents()
    .AddInteractiveServerComponents()
    // The default is 32 KB, which would drop the connection when someone pastes a large file.
    .AddHubOptions(o => o.MaximumReceiveMessageSize = 2 * 1024 * 1024);
builder.Services.AddSingleton<WorkspaceService>();

// Code execution goes through a Judge0 server. With no setting it uses the free public one,
// which needs no key and no server of your own. To self-host, see docker-compose.judge0.yml.
builder.Services.AddHttpClient<CodeRunner>(c =>
{
    var baseUrl = builder.Configuration["Judge0:BaseUrl"] ?? "https://ce.judge0.com";
    c.BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/");
    c.Timeout = TimeSpan.FromSeconds(30);
    var token = builder.Configuration["Judge0:AuthToken"];
    if (!string.IsNullOrEmpty(token)) c.DefaultRequestHeaders.Add("X-Auth-Token", token);
});

// Persistence is optional: set ConnectionStrings:Supabase to enable it.
var connectionString = builder.Configuration.GetConnectionString("Supabase");
if (!string.IsNullOrWhiteSpace(connectionString))
{
    builder.Services.AddDbContextFactory<AppDb>(o => o.UseNpgsql(connectionString));
    builder.Services.AddHostedService<PersistenceService>();
}

var app = builder.Build();

app.UseForwardedHeaders();

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/Error", createScopeForErrors: true);
}

app.UseStaticFiles();
app.UseAntiforgery();

app.MapGet("/healthz", () => Results.Text("ok"));
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();

app.Run();
