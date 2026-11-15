using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpBarista.Tools;

[McpServerToolType]
public sealed class BaristaTools(BaristaMachine machine, DelonghiBridge bridge)
{
    internal const string UiUri = "ui://barista/machine";

    private const string ConfirmKey = "confirm";
    private const string RefillConsent = "refill";
    private const string SendConsent = "send";

    [McpServerTool(UseStructuredContent = true, ReadOnly = true), Description(
        "Affiche l'écran tactile interactif de la machine à café Barista (MCP App). " +
        "L'utilisateur peut y choisir une boisson, la taille et l'intensité, puis lancer " +
        "la préparation directement depuis l'écran.")]
    [McpAppUi(ResourceUri = UiUri)]
    public BaristaState show_coffee_machine() => machine.GetState();

    [McpServerTool(UseStructuredContent = true, ReadOnly = true), Description(
        "Retourne l'état courant de la machine Barista (niveaux, compteurs, préparation en cours).")]
    [McpAppUi(ResourceUri = UiUri, Visibility = [McpUiToolVisibility.App])]
    public BaristaState barista_get_state() => machine.GetState();

    [McpServerTool(UseStructuredContent = true), Description(
        "Lance la préparation d'une boisson sur la machine Barista. " +
        "Si le pont De'Longhi est activé, la commande est aussi envoyée à la machine réelle. " +
        "beverageId : ristretto, espresso, lungo, doppio, americano, cappuccino, latte_macchiato, hot_water. " +
        "L'utilisateur est invité à confirmer si un réservoir est insuffisant (remplissage proposé) " +
        "ou si la commande part vers la machine réelle.")]
    [McpAppUi(ResourceUri = UiUri)]
    public async Task<BaristaState> barista_brew(
        McpServer server,
        RequestContext<CallToolRequestParams> context,
        IProgress<ProgressNotificationValue> progress,
        [McpHeader("Beverage"), Description("Identifiant de la boisson (ex. espresso, cappuccino)")] string beverageId,
        [Description("Taille de la boisson : S, M ou L")] string size = "M",
        [Description("Intensité : douce, normale ou forte")] string intensity = "normale",
        [Description(
            "true si l'utilisateur a déjà confirmé l'envoi à la machine réelle : aucune confirmation n'est demandée. " +
            "À n'utiliser qu'après accord explicite de l'utilisateur.")] bool confirmed = false,
        [Description(
            "true pour attendre la fin de la préparation et renvoyer l'état final (progression notifiée). " +
            "Annuler l'appel ou la tâche arrête alors la préparation.")] bool wait = false,
        CancellationToken ct = default)
    {
        // Valide la demande (boisson connue, machine allumée et libre) avant toute question à l'utilisateur
        var plan = machine.PlanBrew(beverageId, size, intensity);

        if (await ConfirmAsync(server, context, plan, confirmed, ct))
            machine.Refill();

        var state = machine.StartBrew(beverageId, size, intensity);
        try
        {
            await bridge.BrewAsync(beverageId, ct);
        }
        catch
        {
            machine.Stop(); // garde la simulation cohérente avec la machine réelle
            throw;
        }

        if (!wait)
            return state;

        try
        {
            return await machine.WaitForBrewEndAsync(
                brewing => progress.Report(new ProgressNotificationValue
                {
                    Progress = brewing.Progress,
                    Total = 100,
                    Message = $"{brewing.BeverageName} : {brewing.Progress} %",
                }),
                ct);
        }
        catch (OperationCanceledException)
        {
            machine.Stop();
            await bridge.StopAsync(CancellationToken.None);
            throw;
        }
    }

    /// <summary>
    /// Seule une préparation attendue jusqu'au bout (<c>wait: true</c>) vaut une tâche de fond :
    /// les autres tools répondent immédiatement, et l'écran interroge l'état en continu.
    /// </summary>
    internal static McpTaskExecutionMode SelectTaskExecutionMode(RequestContext<CallToolRequestParams> request) =>
        request.Params is { Name: nameof(barista_brew), Arguments: { } arguments }
        && arguments.TryGetValue("wait", out var wait)
        && wait.ValueKind == JsonValueKind.True
            ? McpTaskExecutionMode.Optional
            : McpTaskExecutionMode.Synchronous;

    /// <summary>
    /// Obtient l'accord de l'utilisateur lorsque la préparation a un effet qu'il n'a pas
    /// demandé explicitement (remplissage des réservoirs, envoi à la machine réelle).
    /// </summary>
    /// <returns>true si l'utilisateur a accepté le remplissage des réservoirs.</returns>
    private async Task<bool> ConfirmAsync(
        McpServer server,
        RequestContext<CallToolRequestParams> context,
        BrewPlan plan,
        bool confirmed,
        CancellationToken ct)
    {
        var needsRefill = plan.Shortages.Count > 0;
        if (confirmed || (!needsRefill && !bridge.Enabled))
            return false;

        ElicitResult? answer;
        var refillAccepted = needsRefill;

        if (context.Params?.InputResponses?.TryGetValue(ConfirmKey, out var response) is true)
        {
            // Second passage (MRTR) : le client rejoue l'appel avec la réponse de l'utilisateur.
            // On ne remplit que si le remplissage figurait dans la question acceptée.
            answer = response.Deserialize(InputResponse.ElicitResultJsonTypeInfo);
            refillAccepted = needsRefill && context.Params.RequestState == RefillConsent;
        }
        else
        {
            var name = plan.Beverage.Name;
            var question = new ElicitRequestParams
            {
                Message = (needsRefill, bridge.Enabled) switch
                {
                    (true, true) =>
                        $"Niveau insuffisant ({string.Join(", ", plan.Shortages)}) pour préparer « {name} ». " +
                        "Remplir les réservoirs simulés puis envoyer la commande à la machine De'Longhi réelle ? " +
                        "Vérifiez qu'une tasse est en place.",
                    (true, false) =>
                        $"Niveau insuffisant ({string.Join(", ", plan.Shortages)}) pour préparer « {name} ». " +
                        "Remplir les réservoirs et lancer la préparation ?",
                    _ =>
                        $"Envoyer « {name} » à la machine De'Longhi réelle ? Vérifiez qu'une tasse est en place.",
                },
                RequestedSchema = new(),
            };

            try
            {
                // Dans une tâche de fond (extension Tasks), le SDK achemine la question par
                // tasks/get + tasks/update ; une InputRequiredException y ferait échouer la tâche.
                answer = await server.ElicitAsync(question, ct);
            }
            catch (InvalidOperationException)
            {
                // Requête sans état : pas de canal serveur → client. La question voyage dans le
                // résultat et le client rejoue l'appel avec la réponse (MRTR, 2026-07-28).
                if (server.IsMrtrSupported)
                {
                    throw new InputRequiredException(
                        inputRequests: new Dictionary<string, InputRequest>
                        {
                            [ConfirmKey] = InputRequest.ForElicitation(question),
                        },
                        requestState: needsRefill ? RefillConsent : SendConsent);
                }

                // Client sans MRTR ni session : aucune question possible. Un niveau insuffisant
                // est signalé par StartBrew ; l'envoi à la machine réelle exige confirmed=true.
                if (needsRefill)
                    return false;

                throw new McpException(
                    "Cette commande sera envoyée à la machine De'Longhi réelle. Demandez à l'utilisateur de confirmer " +
                    "(tasse en place ?), puis rappelez barista_brew avec confirmed=true.");
            }
        }

        if (answer?.IsAccepted is not true)
            throw new McpException("Préparation annulée : l'utilisateur n'a pas confirmé.");

        return refillAccepted;
    }

    [McpServerTool(UseStructuredContent = true), Description(
        "Arrête la préparation en cours sur la machine Barista (et sur la machine réelle si le pont est activé).")]
    [McpAppUi(ResourceUri = UiUri)]
    public async Task<BaristaState> barista_stop(CancellationToken ct = default)
    {
        await bridge.StopAsync(ct);
        return machine.Stop();
    }

    [McpServerTool(UseStructuredContent = true), Description(
        "Allume ou éteint la machine Barista (et la machine réelle si le pont est activé).")]
    [McpAppUi(ResourceUri = UiUri)]
    public async Task<BaristaState> barista_power(
        [Description("true pour allumer, false pour éteindre")] bool on,
        CancellationToken ct = default)
    {
        await bridge.SetPowerAsync(on, ct);
        return machine.SetPower(on);
    }

    [McpServerTool(UseStructuredContent = true), Description(
        "Remplit les réservoirs (eau, grains, lait) de la machine Barista à 100 %.")]
    [McpAppUi(ResourceUri = UiUri, Visibility = [McpUiToolVisibility.App, McpUiToolVisibility.Model])]
    public BaristaState barista_refill() => machine.Refill();
}
