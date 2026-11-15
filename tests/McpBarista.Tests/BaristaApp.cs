using System.Diagnostics;
using McpBarista;
using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using ModelContextProtocol.Client;

namespace McpBarista.Tests;

/// <summary>Horloge accélérée : une préparation de 30 s dure 30 ms avec un facteur 1000.</summary>
internal sealed class FastTimeProvider(double factor) : TimeProvider
{
    private readonly DateTimeOffset _origin = DateTimeOffset.UtcNow;
    private readonly long _start = Stopwatch.GetTimestamp();

    public override DateTimeOffset GetUtcNow() => _origin + Stopwatch.GetElapsedTime(_start) * factor;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, Scale(dueTime), Scale(period));

    private TimeSpan Scale(TimeSpan value) => value == Timeout.InfiniteTimeSpan ? value : value / factor;
}

/// <summary>Pont De'Longhi factice : enregistre les commandes au lieu de les envoyer au cloud.</summary>
internal sealed class FakeBridge(bool enabled) : DelonghiBridge(null, NullLogger<DelonghiBridge>.Instance)
{
    private int _stops;

    public List<string> Brewed { get; } = [];
    public int Stops => Volatile.Read(ref _stops);

    public override bool Enabled => enabled;

    public override Task BrewAsync(string beverageId, CancellationToken ct = default)
    {
        lock (Brewed) Brewed.Add(beverageId);
        return Task.CompletedTask;
    }

    public override Task StopAsync(CancellationToken ct = default)
    {
        Interlocked.Increment(ref _stops);
        return Task.CompletedTask;
    }

    public override Task SetPowerAsync(bool on, CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>
/// Serveur Barista hébergé sur Kestrel (port local éphémère), avec le même enregistrement MCP
/// que l'application. Le pont est toujours un <see cref="FakeBridge"/> : aucun test ne peut
/// atteindre une machine réelle.
/// </summary>
internal sealed class BaristaApp : IAsyncDisposable
{
    private readonly WebApplication _app;

    public BaristaApp(bool realMachine = false, double timeFactor = 1000)
    {
        Bridge = new FakeBridge(realMachine);

        var builder = WebApplication.CreateSlimBuilder();
        builder.Logging.ClearProviders();
        builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(2));
        builder.Services.AddSingleton<TimeProvider>(new FastTimeProvider(timeFactor));
        builder.Services.AddSingleton<BaristaMachine>();
        builder.Services.AddSingleton<DelonghiBridge>(Bridge);
        builder.Services.AddBaristaMcpServer();

        _app = builder.Build();
        _app.Urls.Add("http://127.0.0.1:0");
        _app.MapMcp("/mcp");
        _app.Start();
    }

    public FakeBridge Bridge { get; }

    public BaristaMachine Machine => _app.Services.GetRequiredService<BaristaMachine>();

    public async Task<McpClient> ConnectAsync(McpClientOptions? options = null, DelegatingHandler? handler = null)
    {
        HttpMessageHandler pipeline = new SocketsHttpHandler();
        if (handler is not null)
        {
            handler.InnerHandler = pipeline;
            pipeline = handler;
        }

        var transport = new HttpClientTransport(
            new HttpClientTransportOptions
            {
                Endpoint = new Uri($"{_app.Urls.First()}/mcp"),
                TransportMode = HttpTransportMode.StreamableHttp,
            },
            new HttpClient(pipeline),
            ownsHttpClient: true);
        return await McpClient.CreateAsync(transport, options);
    }

    public async ValueTask DisposeAsync()
    {
        await _app.StopAsync();
        await _app.DisposeAsync();
    }
}
