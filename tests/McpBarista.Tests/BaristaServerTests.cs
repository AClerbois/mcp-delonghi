using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using McpBarista.Resources;
using ModelContextProtocol;
using ModelContextProtocol.Client;
using ModelContextProtocol.Extensions.Skills;
using ModelContextProtocol.Extensions.Tasks;
using ModelContextProtocol.Protocol;
using Xunit;

#pragma warning disable MCPEXP005 // API cliente MCP Skills expérimentale

namespace McpBarista.Tests;

/// <summary>
/// Tests de bout en bout : le serveur Barista réel, piloté par le client du SDK MCP.
/// </summary>
public class BaristaServerTests
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);

    private static McpClientOptions AnswerElicitations(List<string> prompts, string action) => new()
    {
        Handlers = new McpClientHandlers
        {
            ElicitationHandler = (request, _) =>
            {
                prompts.Add(request?.Message ?? "");
                return ValueTask.FromResult(new ElicitResult { Action = action });
            },
        },
    };

    private static async Task<CallToolResult> BrewAsync(McpClient client, string beverageId, params (string Name, object? Value)[] options)
    {
        var arguments = new Dictionary<string, object?> { ["beverageId"] = beverageId };
        foreach (var (name, value) in options)
            arguments[name] = value;

        var tool = (await client.ListToolsAsync()).Single(t => t.Name == "barista_brew");
        return await tool.CallAsync(arguments).AsTask().WaitAsync(Patience);
    }

    private static CallToolRequestParams BrewAndWaitRequest(string beverageId, string size) => new()
    {
        Name = "barista_brew",
        Arguments = new Dictionary<string, JsonElement>
        {
            ["beverageId"] = JsonSerializer.SerializeToElement(beverageId),
            ["size"] = JsonSerializer.SerializeToElement(size),
            ["wait"] = JsonSerializer.SerializeToElement(true),
        },
    };

    private static string ErrorText(CallToolResult result) =>
        string.Join(" ", result.Content.OfType<TextContentBlock>().Select(c => c.Text));

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var cts = new CancellationTokenSource(Patience);
        while (!condition())
            await Task.Delay(20, cts.Token);
    }

    private static async Task<GetTaskResult> WaitForTaskEndAsync(McpClient client, string taskId)
    {
        using var cts = new CancellationTokenSource(Patience);
        while (true)
        {
            var task = await client.GetTaskAsync(taskId, cts.Token);
            if (task is not (WorkingTaskResult or InputRequiredTaskResult))
                return task;
            await Task.Delay(20, cts.Token);
        }
    }

    // ---------------------------------------------------------------- MRTR

    [Fact]
    public async Task Brew_on_real_machine_asks_the_user_then_brews_once_accepted()
    {
        await using var app = new BaristaApp(realMachine: true);
        var prompts = new List<string>();
        await using var client = await app.ConnectAsync(AnswerElicitations(prompts, "accept"));

        var result = await BrewAsync(client, "espresso");

        Assert.NotEqual(true, result.IsError);
        Assert.Contains("machine De'Longhi réelle", Assert.Single(prompts));
        Assert.Equal(["espresso"], app.Bridge.Brewed);
        Assert.Equal("espresso", app.Machine.GetState().Brewing?.BeverageId);
    }

    [Fact]
    public async Task Brew_on_real_machine_is_not_sent_when_the_user_declines()
    {
        await using var app = new BaristaApp(realMachine: true);
        var prompts = new List<string>();
        await using var client = await app.ConnectAsync(AnswerElicitations(prompts, "decline"));

        var result = await BrewAsync(client, "espresso");

        Assert.True(result.IsError);
        Assert.Single(prompts);
        Assert.Empty(app.Bridge.Brewed);
        Assert.Null(app.Machine.GetState().Brewing);
    }

    [Fact]
    public async Task Brew_with_an_empty_tank_offers_to_refill_then_brews()
    {
        await using var app = new BaristaApp();
        var prompts = new List<string>();
        await using var client = await app.ConnectAsync(AnswerElicitations(prompts, "accept"));

        // Trois grandes eaux chaudes vident le réservoir (85 % au départ, 26 % par boisson)
        for (var i = 0; i < 3; i++)
            Assert.NotEqual(true, (await BrewAsync(client, "hot_water", ("size", "L"), ("wait", true))).IsError);
        Assert.Empty(prompts);
        Assert.True(app.Machine.GetState().WaterLevel < 26);

        var result = await BrewAsync(client, "hot_water", ("size", "L"));

        Assert.NotEqual(true, result.IsError);
        Assert.Contains("eau", Assert.Single(prompts));
        var state = app.Machine.GetState();
        Assert.Equal("hot_water", state.Brewing?.BeverageId);
        Assert.Equal(100, state.WaterLevel);
    }

    [Fact]
    public async Task Client_without_mrtr_must_pass_confirmed_to_reach_the_real_machine()
    {
        await using var app = new BaristaApp(realMachine: true);
        await using var client = await app.ConnectAsync(new McpClientOptions { ProtocolVersion = "2025-11-25" });

        var refused = await BrewAsync(client, "espresso");

        Assert.True(refused.IsError);
        Assert.Contains("confirmed=true", ErrorText(refused));
        Assert.Empty(app.Bridge.Brewed);

        var accepted = await BrewAsync(client, "espresso", ("confirmed", true));

        Assert.NotEqual(true, accepted.IsError);
        Assert.Equal(["espresso"], app.Bridge.Brewed);
    }

    // --------------------------------------------------------------- Tasks

    [Fact]
    public async Task Brew_as_a_task_runs_in_the_background_until_the_drink_is_ready()
    {
        await using var app = new BaristaApp();
        await using var client = await app.ConnectAsync();
        var before = app.Machine.GetState().Counters["ristretto"];
        // Le client ne recopie beverageId dans l'en-tête Mcp-Param-Beverage qu'une fois le schéma du tool connu
        await client.ListToolsAsync();

        var call = await client.CallToolAsTaskAsync(BrewAndWaitRequest("ristretto", "S"));

        Assert.True(call.IsTask);
        Assert.IsType<CompletedTaskResult>(await WaitForTaskEndAsync(client, call.TaskCreated!.TaskId));
        var state = app.Machine.GetState();
        Assert.Null(state.Brewing);
        Assert.Equal(before + 1, state.Counters["ristretto"]);
    }

    [Fact]
    public async Task Cancelling_the_task_stops_the_brew()
    {
        // Facteur 10 : le latte macchiato L dure ~7 s, de quoi l'annuler en cours de route
        await using var app = new BaristaApp(realMachine: true, timeFactor: 10);
        await using var client = await app.ConnectAsync();
        var request = BrewAndWaitRequest("latte_macchiato", "L");
        request.Arguments!["confirmed"] = JsonSerializer.SerializeToElement(true);
        await client.ListToolsAsync();

        var call = await client.CallToolAsTaskAsync(request);
        Assert.True(call.IsTask);
        var taskId = call.TaskCreated!.TaskId;
        await WaitUntilAsync(() => app.Machine.GetState().Brewing is not null);

        await client.CancelTaskAsync(taskId);

        await WaitUntilAsync(() => app.Bridge.Stops == 1);
        var state = app.Machine.GetState();
        Assert.Null(state.Brewing);
        Assert.Null(state.LastCompleted);
        Assert.IsType<CancelledTaskResult>(await WaitForTaskEndAsync(client, taskId));
    }

    [Fact]
    public async Task Confirmation_asked_from_a_task_reaches_the_user()
    {
        await using var app = new BaristaApp(realMachine: true);
        var prompts = new List<string>();
        await using var client = await app.ConnectAsync(AnswerElicitations(prompts, "accept"));
        await client.ListToolsAsync();

        var result = await client.CallToolWithPollingAsync(BrewAndWaitRequest("espresso", "M")).AsTask().WaitAsync(Patience);

        Assert.NotEqual(true, result.IsError);
        Assert.Single(prompts);
        Assert.Equal(["espresso"], app.Bridge.Brewed);
        Assert.Equal("espresso", app.Machine.GetState().LastCompleted?.BeverageId);
    }

    [Fact]
    public async Task Instant_tools_never_become_tasks()
    {
        await using var app = new BaristaApp();
        await using var client = await app.ConnectAsync();

        var call = await client.CallToolAsTaskAsync(new CallToolRequestParams { Name = "barista_refill" });

        Assert.False(call.IsTask);
        Assert.NotEqual(true, call.Result!.IsError);
    }

    // -------------------------------------------------------------- Skills

    [Fact]
    public async Task Barista_skill_is_published_and_its_file_matches_the_manifest()
    {
        await using var app = new BaristaApp();
        await using var client = await app.ConnectAsync();

        var skill = Assert.Single(await client.ListSkillsAsync());
        Assert.Equal("skill://barista/SKILL.md", skill.Uri);

        // ReadSkillResourceAsync vérifie la taille et l'empreinte annoncées dans le manifeste
        var contents = await client.ReadSkillResourceAsync(skill, skill.Uri);
        var text = Assert.IsType<TextResourceContents>(Assert.Single(contents.Contents)).Text;
        Assert.Contains("barista_brew", text);
    }

    // ---------------------------------------------------------- [McpHeader]

    private sealed class BeverageHeaderRecorder : DelegatingHandler
    {
        public ConcurrentQueue<string> Values { get; } = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            if (request.Headers.TryGetValues("Mcp-Param-Beverage", out var values))
                Values.Enqueue(string.Join(",", values));
            return base.SendAsync(request, ct);
        }
    }

    [Fact]
    public async Task Beverage_id_is_mirrored_into_an_http_header()
    {
        await using var app = new BaristaApp();
        var recorder = new BeverageHeaderRecorder();
        await using var client = await app.ConnectAsync(handler: recorder);

        var result = await BrewAsync(client, "cappuccino");

        Assert.NotEqual(true, result.IsError);
        Assert.Equal(["cappuccino"], recorder.Values);
    }

    // -------------------------------------------------- subscriptions/listen

    [Fact]
    public async Task Listening_client_is_notified_when_the_machine_state_changes()
    {
        await using var app = new BaristaApp();
        await using var client = await app.ConnectAsync();

        var acknowledged = Channel.CreateUnbounded<JsonRpcNotification>();
        var updated = Channel.CreateUnbounded<JsonRpcNotification>();
        await using var ackHandler = client.RegisterNotificationHandler(
            NotificationMethods.SubscriptionsAcknowledgedNotification,
            (notification, _) => { acknowledged.Writer.TryWrite(notification); return default; });
        await using var updatedHandler = client.RegisterNotificationHandler(
            NotificationMethods.ResourceUpdatedNotification,
            (notification, _) => { updated.Writer.TryWrite(notification); return default; });

        using var listening = new CancellationTokenSource();
        var listen = client.SendRequestAsync(
            new JsonRpcRequest
            {
                Method = RequestMethods.SubscriptionsListen,
                Params = JsonSerializer.SerializeToNode(
                    new SubscriptionsListenRequestParams
                    {
                        Notifications = new SubscriptionsListenNotifications
                        {
                            ResourceSubscriptions = [BaristaStateResources.StateUri],
                        },
                    },
                    McpJsonUtilities.DefaultOptions),
            },
            listening.Token);

        var ack = await acknowledged.Reader.ReadAsync().AsTask().WaitAsync(Patience);
        var subscriptionId = ack.Params?["_meta"]?[MetaKeys.SubscriptionId]?.ToJsonString();
        Assert.NotNull(subscriptionId);
        Assert.Equal(
            BaristaStateResources.StateUri,
            ack.Params?["notifications"]?["resourceSubscriptions"]?[0]?.GetValue<string>());

        await client.CallToolAsync("barista_refill");

        var notification = await updated.Reader.ReadAsync().AsTask().WaitAsync(Patience);
        Assert.Equal(BaristaStateResources.StateUri, notification.Params?["uri"]?.GetValue<string>());
        Assert.Equal(subscriptionId, notification.Params?["_meta"]?[MetaKeys.SubscriptionId]?.ToJsonString());

        var resource = await client.ReadResourceAsync(BaristaStateResources.StateUri);
        var json = JsonNode.Parse(Assert.IsType<TextResourceContents>(Assert.Single(resource.Contents)).Text);
        Assert.Equal(100, json?["waterLevel"]?.GetValue<int>());

        await listening.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => listen.WaitAsync(Patience));
    }

    [Fact]
    public async Task Resource_subscriptions_are_advertised_only_to_clients_that_can_listen()
    {
        await using var app = new BaristaApp();
        await using var modern = await app.ConnectAsync();
        await using var legacy = await app.ConnectAsync(new McpClientOptions { ProtocolVersion = "2025-11-25" });

        Assert.True(modern.ServerCapabilities.Resources?.Subscribe);
        Assert.NotEqual(true, legacy.ServerCapabilities.Resources?.Subscribe);
    }
}
