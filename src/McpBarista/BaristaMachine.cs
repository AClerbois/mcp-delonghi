using ModelContextProtocol;

namespace McpBarista;

public sealed record BeverageSpec(
    string Id,
    string Name,
    string Icon,
    int BaseDurationSeconds,
    int WaterUse,
    int BeansUse,
    int MilkUse);

public sealed record BrewingInfo(
    string BeverageId,
    string BeverageName,
    string Icon,
    string Size,
    string Intensity,
    int DurationSeconds,
    int Progress,
    int SecondsRemaining);

public sealed record CompletedBrew(
    string BeverageId,
    string BeverageName,
    string Icon,
    DateTimeOffset CompletedAt);

public sealed record BaristaState(
    bool PowerOn,
    int WaterLevel,
    int BeansLevel,
    int MilkLevel,
    BrewingInfo? Brewing,
    CompletedBrew? LastCompleted,
    IReadOnlyDictionary<string, int> Counters,
    int TotalBrews,
    IReadOnlyList<BeverageSpec> Menu,
    string? Alert);

/// <summary>
/// Machine à café virtuelle : simule l'état d'une machine De'Longhi
/// (niveaux, compteurs, préparation en cours) pour la MCP App Barista.
/// </summary>
public sealed class BaristaMachine(TimeProvider time)
{
    public static readonly IReadOnlyList<BeverageSpec> Menu =
    [
        new("ristretto",       "Ristretto",       "🥃", 18,  3, 10, 0),
        new("espresso",        "Espresso",        "☕", 25,  5, 10, 0),
        new("lungo",           "Lungo",           "🫖", 35, 10, 10, 0),
        new("doppio",          "Doppio+",         "⚡", 40,  8, 18, 0),
        new("americano",       "Americano",       "🌎", 45, 15, 10, 0),
        new("cappuccino",      "Cappuccino",      "🍮", 50,  6, 10, 12),
        new("latte_macchiato", "Latte Macchiato", "🥛", 55,  5, 10, 18),
        new("hot_water",       "Eau chaude",      "💧", 20, 20,  0, 0),
    ];

    private readonly object _lock = new();
    private bool _powerOn = true;
    private int _waterLevel = 85;
    private int _beansLevel = 70;
    private int _milkLevel = 60;
    private CompletedBrew? _lastCompleted;

    private readonly Dictionary<string, int> _counters = new()
    {
        ["ristretto"] = 41,
        ["espresso"] = 342,
        ["lungo"] = 87,
        ["doppio"] = 23,
        ["americano"] = 56,
        ["cappuccino"] = 128,
        ["latte_macchiato"] = 64,
        ["hot_water"] = 19,
    };

    private BrewSession? _current;

    private sealed record BrewSession(
        BeverageSpec Beverage,
        string Size,
        string Intensity,
        DateTimeOffset StartedAt,
        int DurationSeconds,
        int WaterUse,
        int BeansUse,
        int MilkUse);

    public BaristaState GetState()
    {
        lock (_lock)
        {
            Refresh();
            return BuildState();
        }
    }

    public BaristaState StartBrew(string beverageId, string size, string intensity)
    {
        lock (_lock)
        {
            Refresh();

            if (!_powerOn)
                throw new McpException("La machine est éteinte. Allumez-la d'abord (barista_power).");
            if (_current is not null)
                throw new McpException($"Une préparation est déjà en cours ({_current.Beverage.Name}). Attendez la fin ou arrêtez-la avec barista_stop.");

            var beverage = Menu.FirstOrDefault(b => b.Id == beverageId)
                ?? throw new McpException($"Boisson inconnue « {beverageId} ». Boissons disponibles : {string.Join(", ", Menu.Select(b => b.Id))}.");

            size = size.ToUpperInvariant() switch
            {
                "S" => "S",
                "M" => "M",
                "L" => "L",
                _ => throw new McpException("Taille invalide. Valeurs acceptées : S, M, L."),
            };
            intensity = intensity.ToLowerInvariant() switch
            {
                "douce" => "douce",
                "normale" => "normale",
                "forte" => "forte",
                _ => throw new McpException("Intensité invalide. Valeurs acceptées : douce, normale, forte."),
            };

            var sizeFactor = size switch { "S" => 0.75, "L" => 1.3, _ => 1.0 };
            var beansFactor = intensity switch { "douce" => 0.8, "forte" => 1.3, _ => 1.0 };

            var duration = Math.Max(5, (int)Math.Round(beverage.BaseDurationSeconds * sizeFactor));
            var waterUse = (int)Math.Ceiling(beverage.WaterUse * sizeFactor);
            var beansUse = (int)Math.Ceiling(beverage.BeansUse * beansFactor);
            var milkUse = beverage.MilkUse;

            if (_waterLevel < waterUse)
                throw new McpException("Réservoir d'eau insuffisant. Remplissez la machine (barista_refill).");
            if (_beansLevel < beansUse)
                throw new McpException("Plus assez de grains de café. Remplissez la machine (barista_refill).");
            if (_milkLevel < milkUse)
                throw new McpException("Plus assez de lait. Remplissez la machine (barista_refill).");

            _current = new BrewSession(beverage, size, intensity, time.GetUtcNow(), duration, waterUse, beansUse, milkUse);
            return BuildState();
        }
    }

    public BaristaState Stop()
    {
        lock (_lock)
        {
            Refresh();
            _current = null;
            return BuildState();
        }
    }

    public BaristaState SetPower(bool on)
    {
        lock (_lock)
        {
            Refresh();
            _powerOn = on;
            if (!on)
                _current = null;
            return BuildState();
        }
    }

    public BaristaState Refill()
    {
        lock (_lock)
        {
            Refresh();
            _waterLevel = 100;
            _beansLevel = 100;
            _milkLevel = 100;
            return BuildState();
        }
    }

    /// <summary>Finalise la préparation en cours si sa durée est écoulée.</summary>
    private void Refresh()
    {
        if (_current is null)
            return;

        var elapsed = time.GetUtcNow() - _current.StartedAt;
        if (elapsed < TimeSpan.FromSeconds(_current.DurationSeconds))
            return;

        _waterLevel = Math.Max(0, _waterLevel - _current.WaterUse);
        _beansLevel = Math.Max(0, _beansLevel - _current.BeansUse);
        _milkLevel = Math.Max(0, _milkLevel - _current.MilkUse);
        _counters[_current.Beverage.Id] = _counters.GetValueOrDefault(_current.Beverage.Id) + 1;
        _lastCompleted = new CompletedBrew(
            _current.Beverage.Id,
            _current.Beverage.Name,
            _current.Beverage.Icon,
            _current.StartedAt + TimeSpan.FromSeconds(_current.DurationSeconds));
        _current = null;
    }

    private BaristaState BuildState()
    {
        BrewingInfo? brewing = null;
        if (_current is not null)
        {
            var elapsed = (time.GetUtcNow() - _current.StartedAt).TotalSeconds;
            var progress = Math.Clamp((int)(elapsed * 100 / _current.DurationSeconds), 0, 99);
            brewing = new BrewingInfo(
                _current.Beverage.Id,
                _current.Beverage.Name,
                _current.Beverage.Icon,
                _current.Size,
                _current.Intensity,
                _current.DurationSeconds,
                progress,
                Math.Max(0, (int)Math.Ceiling(_current.DurationSeconds - elapsed)));
        }

        string? alert = null;
        if (_waterLevel < 15) alert = "💧 Réservoir d'eau presque vide";
        else if (_beansLevel < 15) alert = "🫘 Niveau de grains faible";
        else if (_milkLevel < 15) alert = "🥛 Niveau de lait faible";

        return new BaristaState(
            _powerOn,
            _waterLevel,
            _beansLevel,
            _milkLevel,
            brewing,
            _lastCompleted,
            new Dictionary<string, int>(_counters),
            _counters.Values.Sum(),
            Menu,
            alert);
    }
}
