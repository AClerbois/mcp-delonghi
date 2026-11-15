using System.ComponentModel;
using ModelContextProtocol.Extensions.Apps;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;

namespace McpBarista.Resources;

[McpServerResourceType]
public sealed class BaristaUiResources
{
    private static readonly Lazy<string> Html = new(() =>
    {
        using var stream = typeof(BaristaUiResources).Assembly
            .GetManifestResourceStream("McpBarista.UI.machine.html")
            ?? throw new InvalidOperationException("Ressource embarquée 'McpBarista.UI.machine.html' introuvable.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    });

    [McpServerResource(
        UriTemplate = "ui://barista/machine",
        Name = "barista_machine_screen",
        MimeType = McpApps.HtmlMimeType)]
    [Description("Écran tactile interactif de la machine à café Barista (MCP App).")]
    public static TextResourceContents machine_screen() => new()
    {
        Uri = "ui://barista/machine",
        MimeType = McpApps.HtmlMimeType,
        Text = Html.Value,
    };
}
