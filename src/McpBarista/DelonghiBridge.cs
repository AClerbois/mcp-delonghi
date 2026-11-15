using McpDelonghi.Api;
using McpDelonghi.Auth;
using ModelContextProtocol;

namespace McpBarista;

/// <summary>
/// Pont optionnel entre l'écran Barista et la vraie machine De'Longhi (cloud Ayla).
/// Activé uniquement lorsque les variables d'environnement DELONGHI_EMAIL et
/// DELONGHI_PASSWORD sont définies ; sinon la machine reste une pure simulation.
/// </summary>
public class DelonghiBridge(AylaApiClient? api, ILogger<DelonghiBridge> logger)
{
    public virtual bool Enabled => api is not null;

    /// <summary>
    /// Correspondance entre les identifiants du menu Barista et les clés de recettes
    /// De'Longhi (telles que découvertes via get_beverages). null = aucune recette
    /// équivalente sur la machine réelle.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string?> BeverageKeyMap =
        new Dictionary<string, string?>
        {
            ["ristretto"]       = null, // pas de recette ristretto sur les machines Coffee Link
            ["espresso"]        = "espresso",
            ["lungo"]           = "long_coffee",
            ["doppio"]          = "doppio_pl",
            ["americano"]       = "americano",
            ["cappuccino"]      = "cappuccino",
            ["latte_macchiato"] = "latte_macch",
            ["hot_water"]       = "hot_water",
        };

    /// <summary>Lance la préparation sur la machine réelle. No-op si le pont est désactivé.</summary>
    public virtual async Task BrewAsync(string beverageId, CancellationToken ct = default)
    {
        if (api is null) return;

        if (!BeverageKeyMap.TryGetValue(beverageId, out var key))
            key = beverageId; // boisson hors mapping : on tente la clé telle quelle

        if (key is null)
            throw new McpException(
                $"« {beverageId} » n'a pas de recette équivalente sur la machine De'Longhi réelle.");

        try
        {
            await api.BrewBeverageAsync(key, ct: ct);
            logger.LogInformation("Commande envoyée à la machine réelle : {Key}", key);
        }
        catch (Exception ex) when (ex is DelonghiApiException or DelonghiAuthException or HttpRequestException)
        {
            throw new McpException($"Machine De'Longhi : {ex.Message}", ex);
        }
    }

    /// <summary>Annule la préparation en cours sur la machine réelle.</summary>
    public virtual async Task StopAsync(CancellationToken ct = default)
    {
        if (api is null) return;

        try
        {
            await api.StopBrewAsync(ct);
        }
        catch (Exception ex) when (ex is DelonghiApiException or DelonghiAuthException or HttpRequestException)
        {
            throw new McpException($"Machine De'Longhi : {ex.Message}", ex);
        }
    }

    /// <summary>Allume ou éteint la machine réelle.</summary>
    public virtual async Task SetPowerAsync(bool on, CancellationToken ct = default)
    {
        if (api is null) return;

        try
        {
            if (on) await api.PowerOnAsync(ct);
            else await api.PowerOffAsync(ct);
        }
        catch (Exception ex) when (ex is DelonghiApiException or DelonghiAuthException or HttpRequestException)
        {
            throw new McpException($"Machine De'Longhi : {ex.Message}", ex);
        }
    }
}
