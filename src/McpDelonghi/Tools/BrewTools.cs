using McpDelonghi.Api;
using ModelContextProtocol;
using ModelContextProtocol.Server;
using System.ComponentModel;
using System.Text.Json;

namespace McpDelonghi.Tools;

[McpServerToolType]
public sealed class BrewTools(AylaApiClient api)
{
    [McpServerTool(ReadOnly = true), Description(
        "Returns beverage keys discovered from recipe properties on your De'Longhi machine. " +
        "The list may include placeholders or recipes that the machine cannot currently prepare. " +
        "Use the returned 'key' values with the brew_beverage tool.")]
    public async Task<string> get_beverages(CancellationToken ct)
    {
        var beverages = await api.GetAvailableBeveragesAsync(ct);
        if (beverages.Count == 0)
            return "No beverages found. Make sure your machine is connected and powered on.";

        var result = beverages.Select(b => new { key = b.Key, name = b.Name }).ToList();
        return JsonSerializer.Serialize(result, JsonOptions.Default);
    }

    [McpServerTool, Description(
        "Brews a beverage on the De'Longhi machine. " +
        "Use 'get_beverages' first to get valid beverage keys.\n\n" +
        "The machine must be powered on and in Ready state with no blocking alarms. " +
        "Beverages requiring a milk module (cappuccino, latte_macchiato, etc.) " +
        "need the Latte Crema accessory attached.\n\n" +
        "Parameters:\n" +
        "- beverage_key: Key from get_beverages, e.g. 'espresso', 'cappuccino', 'lungo'\n" +
        "- profile: User profile number (1-3, default 2)\n" +
        "- quantity_ml: Optional quantity override in mL (overrides the saved recipe amount).\n" +
        "  Applies to: coffee volume for espresso/lungo/americano, milk volume for milk drinks,\n" +
        "  water volume for hot_water/tea. Typical ranges: espresso 20-60, lungo 80-200,\n" +
        "  hot_water 50-400, milk beverages 50-300. The machine may reject or adjust a requested quantity. " +
        "A successful response confirms only that the command was sent, not that preparation succeeded.")]
    public async Task<string> brew_beverage(
        [Description("Beverage key from get_beverages (e.g. 'espresso', 'cappuccino')")]
        string beverage_key,
        [Description("User profile 1-3 (default 2)")]
        int profile = 2,
        [Description("Optional quantity in mL to override the saved recipe amount")]
        int? quantity_ml = null,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(beverage_key))
            throw new McpException("beverage_key is required.");

        if (profile is < 1 or > 3)
            throw new McpException("profile must be 1, 2, or 3.");

        if (quantity_ml is < 1 or > 1000)
            throw new McpException("quantity_ml must be between 1 and 1000.");

        try
        {
            await api.BrewBeverageAsync(beverage_key, profile, quantity_ml, ct);
            var qtyInfo = quantity_ml.HasValue ? $", {quantity_ml}ml" : "";
            return $"Command sent for '{beverage_key}' (profile {profile}{qtyInfo}). " +
                   "The machine's acceptance and the dispensed quantity have not been confirmed.";
        }
        catch (DelonghiApiException ex)
        {
            throw new McpException(ex.Message, ex);
        }
    }

    [McpServerTool, Description(
        "Stops the current beverage preparation on the De'Longhi machine. " +
        "Sends a cancel command — use with care as it discards the current drink.")]
    public async Task<string> stop_beverage(CancellationToken ct)
    {
        await api.StopBrewAsync(ct);
        return "Stop command sent. Cancellation has not been confirmed.";
    }
}
