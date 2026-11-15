using System.ComponentModel;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Server;

namespace McpBarista.Tools;

[McpServerToolType]
public sealed class BaristaTools(BaristaMachine machine, DelonghiBridge bridge)
{
    internal const string UiUri = "ui://barista/machine";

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
        "beverageId : ristretto, espresso, lungo, doppio, americano, cappuccino, latte_macchiato, hot_water.")]
    [McpAppUi(ResourceUri = UiUri)]
    public async Task<BaristaState> barista_brew(
        [Description("Identifiant de la boisson (ex. espresso, cappuccino)")] string beverageId,
        [Description("Taille de la boisson : S, M ou L")] string size = "M",
        [Description("Intensité : douce, normale ou forte")] string intensity = "normale",
        CancellationToken ct = default)
    {
        // Valide et démarre la simulation d'abord (boisson connue, machine allumée, niveaux…)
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
        return state;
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
