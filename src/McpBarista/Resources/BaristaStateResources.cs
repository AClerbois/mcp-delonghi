using System.ComponentModel;
using System.Text.Json;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpBarista.Resources;

[McpServerResourceType]
public sealed class BaristaStateResources
{
    public const string StateUri = "barista://machine/state";

    [McpServerResource(
        UriTemplate = StateUri,
        Name = "barista_machine_state",
        MimeType = "application/json")]
    [Description(
        "État courant de la machine Barista (JSON). Les changements sont notifiés aux clients " +
        "abonnés à cette URI via subscriptions/listen.")]
    public static TextResourceContents machine_state(BaristaMachine machine) => new()
    {
        Uri = StateUri,
        MimeType = "application/json",
        Text = JsonSerializer.Serialize(machine.GetState(), JsonSerializerOptions.Web),
    };
}
