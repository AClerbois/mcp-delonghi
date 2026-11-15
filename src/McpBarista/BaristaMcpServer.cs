using McpBarista.Resources;
using McpBarista.Tools;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Server;

namespace McpBarista;

public static class BaristaMcpServer
{
    /// <summary>
    /// Enregistre le serveur MCP Barista : transport HTTP, tools, ressources (écran MCP Apps,
    /// état de la machine) et extensions. <see cref="BaristaMachine"/>, <see cref="DelonghiBridge"/>
    /// et <see cref="TimeProvider"/> doivent être enregistrés par l'appelant.
    /// </summary>
    public static IMcpServerBuilder AddBaristaMcpServer(this IServiceCollection services) => services
        .AddMcpServer()
        .WithHttpTransport(http => http.ConfigureSessionOptions = AdvertiseResourceSubscriptions)
        .WithTools<BaristaTools>()
        .WithResources<BaristaUiResources>()
        .WithResources<BaristaStateResources>()
        .WithMcpApps()
        // Tasks : un client qui le demande exécute une préparation longue en tâche de fond
        .WithTasks(
            new InMemoryMcpTaskStore(),
            tasks => tasks.ExecutionModeSelector = BaristaTools.SelectTaskExecutionMode)
        // Skills : chaque sous-dossier de Skills/ contenant un SKILL.md est publié
        .WithSkillsFromSubdirectories(Path.Combine(AppContext.BaseDirectory, "Skills"))
        // subscriptions/listen : pousse les changements d'état de la machine
        .WithSubscriptionsListenHandler(BaristaSubscriptions.ListenAsync);

    /// <summary>
    /// Annonce <c>resources.subscribe</c> aux seuls clients 2026-07-28 et ultérieurs : eux seuls
    /// disposent de <c>subscriptions/listen</c>. Un client plus ancien s'abonnerait par
    /// <c>resources/subscribe</c> sans jamais rien recevoir d'un serveur sans session.
    /// </summary>
    private static Task AdvertiseResourceSubscriptions(HttpContext context, McpServerOptions options, CancellationToken ct)
    {
        // Les révisions du protocole sont des dates ISO : l'ordre des chaînes est l'ordre chronologique
        string? version = context.Request.Headers["MCP-Protocol-Version"];
        if (string.CompareOrdinal(version, "2026-07-28") >= 0)
        {
            options.Capabilities ??= new();
            options.Capabilities.Resources ??= new();
            options.Capabilities.Resources.Subscribe = true;
        }

        return Task.CompletedTask;
    }
}
