using System.Text.Json;
using System.Text.Json.Nodes;
using System.Threading.Channels;
using McpBarista.Resources;
using ModelContextProtocol;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpBarista;

/// <summary>
/// Handler <c>subscriptions/listen</c> : tant que le client garde la requête ouverte, chaque
/// transition de la machine lui est signalée par <c>notifications/resources/updated</c> sur
/// <see cref="BaristaStateResources.StateUri"/>. Fonctionne sans session : le flux est la
/// réponse de la requête elle-même.
/// </summary>
public static class BaristaSubscriptions
{
    public static async ValueTask<EmptyResult> ListenAsync(
        RequestContext<SubscriptionsListenRequestParams> request,
        CancellationToken ct)
    {
        var machine = request.Services!.GetRequiredService<BaristaMachine>();
        var subscriptionId = request.JsonRpcRequest.Id;

        // Seule l'URI d'état est abonnable ; ce handler remplace celui du SDK, donc
        // aucune notification list_changed n'est accordée.
        var granted = request.Params?.Notifications?.ResourceSubscriptions?
            .Contains(BaristaStateResources.StateUri) is true;

        // Les notifications ne portent pas l'état : plusieurs transitions rapprochées
        // peuvent être fusionnées en une seule.
        var changes = Channel.CreateBounded<bool>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropWrite });
        void OnStateChanged(BaristaState _) => changes.Writer.TryWrite(true);

        if (granted)
            machine.StateChanged += OnStateChanged;
        try
        {
            // L'accusé de réception doit être le premier message du flux
            await SendAsync(
                NotificationMethods.SubscriptionsAcknowledgedNotification,
                JsonSerializer.SerializeToNode(
                    new SubscriptionsAcknowledgedNotificationParams
                    {
                        Notifications = new SubscriptionsListenNotifications
                        {
                            ResourceSubscriptions = granted ? [BaristaStateResources.StateUri] : null,
                        },
                    },
                    McpJsonUtilities.DefaultOptions));

            await foreach (var _ in changes.Reader.ReadAllAsync(ct))
            {
                await SendAsync(
                    NotificationMethods.ResourceUpdatedNotification,
                    new JsonObject { ["uri"] = BaristaStateResources.StateUri });
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Fin normale de l'abonnement : le client a fermé ou annulé la requête
        }
        finally
        {
            machine.StateChanged -= OnStateChanged;
        }

        return new EmptyResult();

        Task SendAsync(string method, JsonNode? parameters)
        {
            var paramsObject = parameters as JsonObject ?? new JsonObject();
            paramsObject["_meta"] = new JsonObject
            {
                [MetaKeys.SubscriptionId] = subscriptionId.Id switch
                {
                    string id => JsonValue.Create(id),
                    long id => JsonValue.Create(id),
                    _ => null,
                },
            };

            return request.Server.SendMessageAsync(
                new JsonRpcNotification { Method = method, Params = paramsObject }, ct);
        }
    }
}
