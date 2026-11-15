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

/// <summary>
/// Préparation validée mais pas encore lancée. <see cref="Shortages"/> liste les
/// réservoirs insuffisants (vide = la préparation peut démarrer telle quelle).
/// </summary>
public sealed record BrewPlan(
    BeverageSpec Beverage,
    string Size,
    string Intensity,
    int DurationSeconds,
    int WaterUse,
    int BeansUse,
    int MilkUse,
    IReadOnlyList<string> Shortages);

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
    private ITimer? _completionTimer;

    private sealed record BrewSession(
        BeverageSpec Beverage,
        string Size,
        string Intensity,
        DateTimeOffset StartedAt,
        int DurationSeconds,
        int WaterUse,
        int BeansUse,
        int MilkUse);

    /// <summary>
    /// Déclenché à chaque transition de la machine (préparation lancée, terminée ou
    /// arrêtée, alimentation, remplissage) — pas à chaque point de progression.
    /// </summary>
    public event Action<BaristaState>? StateChanged;

    public BaristaState GetState() => Sync(() => (BuildState(), false));

    /// <summary>
    /// Valide une préparation sans la lancer : mêmes contrôles que <see cref="StartBrew"/>,
    /// sauf que les réservoirs insuffisants sont renvoyés au lieu de lever une erreur.
    /// </summary>
    public BrewPlan PlanBrew(string beverageId, string size, string intensity) =>
        Sync(() => (Plan(beverageId, size, intensity), false));

    public BaristaState StartBrew(string beverageId, string size, string intensity) => Sync(() =>
    {
        var plan = Plan(beverageId, size, intensity);

        if (_waterLevel < plan.WaterUse)
            throw new McpException("Réservoir d'eau insuffisant. Remplissez la machine (barista_refill).");
        if (_beansLevel < plan.BeansUse)
            throw new McpException("Plus assez de grains de café. Remplissez la machine (barista_refill).");
        if (_milkLevel < plan.MilkUse)
            throw new McpException("Plus assez de lait. Remplissez la machine (barista_refill).");

        _current = new BrewSession(plan.Beverage, plan.Size, plan.Intensity, time.GetUtcNow(),
            plan.DurationSeconds, plan.WaterUse, plan.BeansUse, plan.MilkUse);
        ArmCompletionTimer(TimeSpan.FromSeconds(plan.DurationSeconds));
        return (BuildState(), true);
    });

    public BaristaState Stop() => Sync(() =>
    {
        var wasBrewing = _current is not null;
        _current = null;
        DisarmCompletionTimer();
        return (BuildState(), wasBrewing);
    });

    public BaristaState SetPower(bool on) => Sync(() =>
    {
        var changed = _powerOn != on || (!on && _current is not null);
        _powerOn = on;
        if (!on)
        {
            _current = null;
            DisarmCompletionTimer();
        }
        return (BuildState(), changed);
    });

    public BaristaState Refill() => Sync(() =>
    {
        _waterLevel = 100;
        _beansLevel = 100;
        _milkLevel = 100;
        return (BuildState(), true);
    });

    /// <summary>
    /// Attend la fin (ou l'arrêt) de la préparation en cours et renvoie l'état final.
    /// <paramref name="onProgress"/> est appelé environ une fois par seconde.
    /// </summary>
    public async Task<BaristaState> WaitForBrewEndAsync(Action<BrewingInfo>? onProgress, CancellationToken ct)
    {
        while (true)
        {
            var state = GetState();
            if (state.Brewing is null)
                return state;

            onProgress?.Invoke(state.Brewing);
            await Task.Delay(TimeSpan.FromSeconds(1), time, ct);
        }
    }

    /// <summary>
    /// Exécute <paramref name="action"/> sous verrou après avoir finalisé une éventuelle
    /// préparation arrivée à terme, puis notifie <see cref="StateChanged"/> hors verrou.
    /// </summary>
    private T Sync<T>(Func<(T Result, bool Changed)> action)
    {
        BaristaState? changed = null;
        try
        {
            lock (_lock)
            {
                if (Refresh())
                    changed = BuildState();

                var (result, mutated) = action();
                if (mutated)
                    changed = BuildState();
                return result;
            }
        }
        finally
        {
            if (changed is not null)
                StateChanged?.Invoke(changed);
        }
    }

    private BrewPlan Plan(string beverageId, string size, string intensity)
    {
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

        var shortages = new List<string>();
        if (_waterLevel < waterUse) shortages.Add("eau");
        if (_beansLevel < beansUse) shortages.Add("grains");
        if (_milkLevel < milkUse) shortages.Add("lait");

        return new BrewPlan(beverage, size, intensity, duration, waterUse, beansUse, milkUse, shortages);
    }

    private void ArmCompletionTimer(TimeSpan due)
    {
        _completionTimer?.Dispose();
        _completionTimer = time.CreateTimer(_ => OnCompletionTimer(), null, due, Timeout.InfiniteTimeSpan);
    }

    private void DisarmCompletionTimer()
    {
        _completionTimer?.Dispose();
        _completionTimer = null;
    }

    /// <summary>
    /// Finalise la préparation même si personne n'interroge la machine, afin que
    /// <see cref="StateChanged"/> soit déclenché à la fin réelle de la boisson.
    /// </summary>
    private void OnCompletionTimer() => Sync(() =>
    {
        // Minuterie en avance sur l'horloge (ou d'une préparation précédente) : on réarme.
        if (_current is not null)
        {
            var remaining = _current.StartedAt + TimeSpan.FromSeconds(_current.DurationSeconds) - time.GetUtcNow();
            ArmCompletionTimer(remaining < TimeSpan.FromMilliseconds(100) ? TimeSpan.FromMilliseconds(100) : remaining);
        }
        return (true, false);
    });

    /// <summary>Finalise la préparation en cours si sa durée est écoulée.</summary>
    /// <returns>true si une préparation vient d'être finalisée.</returns>
    private bool Refresh()
    {
        if (_current is null)
            return false;

        var elapsed = time.GetUtcNow() - _current.StartedAt;
        if (elapsed < TimeSpan.FromSeconds(_current.DurationSeconds))
            return false;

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
        DisarmCompletionTimer();
        return true;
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
