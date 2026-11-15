using McpBarista;
using ModelContextProtocol;
using Xunit;

namespace McpBarista.Tests;

public class BaristaMachineTests
{
    /// <summary>TimeProvider manuel pour contrôler l'horloge de la simulation.</summary>
    private sealed class ManualTimeProvider : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 1, 1, 8, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
        public void Advance(TimeSpan delta) => Now += delta;
    }

    [Fact]
    public void StartBrew_then_completes_after_duration_and_updates_counters_and_levels()
    {
        var clock = new ManualTimeProvider();
        var machine = new BaristaMachine(clock);
        var initial = machine.GetState();

        var state = machine.StartBrew("espresso", "M", "normale");
        Assert.NotNull(state.Brewing);
        Assert.Equal("espresso", state.Brewing!.BeverageId);

        // En cours à mi-parcours
        clock.Advance(TimeSpan.FromSeconds(state.Brewing.DurationSeconds / 2.0));
        var mid = machine.GetState();
        Assert.NotNull(mid.Brewing);
        Assert.InRange(mid.Brewing!.Progress, 1, 99);

        // Terminé après la durée totale
        clock.Advance(TimeSpan.FromSeconds(state.Brewing.DurationSeconds));
        var done = machine.GetState();
        Assert.Null(done.Brewing);
        Assert.Equal("espresso", done.LastCompleted!.BeverageId);
        Assert.Equal(initial.Counters["espresso"] + 1, done.Counters["espresso"]);
        Assert.True(done.WaterLevel < initial.WaterLevel);
        Assert.True(done.BeansLevel < initial.BeansLevel);
    }

    [Fact]
    public void StartBrew_rejects_when_already_brewing_or_machine_off()
    {
        var clock = new ManualTimeProvider();
        var machine = new BaristaMachine(clock);

        machine.StartBrew("cappuccino", "L", "forte");
        Assert.Throws<McpException>(() => machine.StartBrew("espresso", "M", "normale"));

        machine.SetPower(false);
        Assert.Throws<McpException>(() => machine.StartBrew("espresso", "M", "normale"));
    }

    [Fact]
    public void Stop_cancels_brew_without_incrementing_counter()
    {
        var clock = new ManualTimeProvider();
        var machine = new BaristaMachine(clock);
        var before = machine.GetState().Counters["lungo"];

        machine.StartBrew("lungo", "M", "normale");
        clock.Advance(TimeSpan.FromSeconds(5));
        var state = machine.Stop();

        Assert.Null(state.Brewing);
        Assert.Equal(before, state.Counters["lungo"]);
    }

    [Fact]
    public void StartBrew_rejects_unknown_beverage_size_and_intensity()
    {
        var machine = new BaristaMachine(new ManualTimeProvider());
        Assert.Throws<McpException>(() => machine.StartBrew("mojito", "M", "normale"));
        Assert.Throws<McpException>(() => machine.StartBrew("espresso", "XXL", "normale"));
        Assert.Throws<McpException>(() => machine.StartBrew("espresso", "M", "turbo"));
    }

    [Fact]
    public async Task StateChanged_fires_when_the_brew_completes_without_anyone_polling()
    {
        var machine = new BaristaMachine(new FastTimeProvider(1000));
        var completed = new TaskCompletionSource<BaristaState>(TaskCreationOptions.RunContinuationsAsynchronously);
        machine.StateChanged += state =>
        {
            if (state.Brewing is null && state.LastCompleted is not null)
                completed.TrySetResult(state);
        };

        machine.StartBrew("espresso", "M", "normale");

        var done = await completed.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal("espresso", done.LastCompleted!.BeverageId);
    }

    [Fact]
    public void Refill_restores_all_levels()
    {
        var machine = new BaristaMachine(new ManualTimeProvider());
        var state = machine.Refill();
        Assert.Equal(100, state.WaterLevel);
        Assert.Equal(100, state.BeansLevel);
        Assert.Equal(100, state.MilkLevel);
    }
}
