using McpBarista;
using McpBarista.Resources;
using McpBarista.Tools;
using McpDelonghi.Api;
using McpDelonghi.Auth;
using ModelContextProtocol.Extensions.Apps;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<BaristaMachine>();

// Pont vers la vraie machine De'Longhi : activé si les identifiants Coffee Link
// sont présents dans l'environnement, sinon la machine reste une simulation.
var bridgeEnabled = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DELONGHI_EMAIL"))
                 && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("DELONGHI_PASSWORD"));
if (bridgeEnabled)
{
    // Headers requis par Ayla Networks (406 sans Accept, certains endpoints vérifient le User-Agent)
    builder.Services.AddSingleton(_ =>
    {
        var client = new HttpClient();
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DeLonghiCoffeeLink/5.0.1 (Android)");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        return client;
    });
    builder.Services.AddSingleton<DelonghiAuthService>();
    builder.Services.AddSingleton<AylaApiClient>();
    builder.Services.AddSingleton(sp => new DelonghiBridge(
        sp.GetRequiredService<AylaApiClient>(),
        sp.GetRequiredService<ILogger<DelonghiBridge>>()));
}
else
{
    builder.Services.AddSingleton(sp => new DelonghiBridge(
        null,
        sp.GetRequiredService<ILogger<DelonghiBridge>>()));
}

// MCP server: HTTP transport + tools Barista + ressource UI (MCP Apps)
builder.Services
    .AddMcpServer()
    .WithHttpTransport()
    .WithTools<BaristaTools>()
    .WithResources<BaristaUiResources>()
    .WithMcpApps();

var app = builder.Build();

app.Logger.LogInformation(
    bridgeEnabled
        ? "Pont De'Longhi activé : les commandes Barista sont transmises à la machine réelle."
        : "Pont De'Longhi désactivé (DELONGHI_EMAIL/DELONGHI_PASSWORD absents) : mode simulation pure.");

app.MapMcp("/mcp");

// Port 5200 par défaut (aligné sur .vscode/mcp.json), surchargeable via --urls / ASPNETCORE_URLS
if (builder.Configuration["urls"] is null)
    app.Urls.Add("http://localhost:5200");

app.Run();
