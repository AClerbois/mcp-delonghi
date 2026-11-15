# mcp-delonghi

> ⚠️ **Disclaimer:** This is an **unofficial, community-made** MCP server. It is not affiliated with, endorsed by, or supported by De'Longhi in any way. This project is **purely educational** — its goal is to explore how MCP servers can interact with IoT devices and reverse-engineered cloud APIs. Use at your own risk.

An [MCP](https://modelcontextprotocol.io) server that lets LLMs control a **De'Longhi Eletta Explore** (and compatible models) coffee machine over WiFi via the De'Longhi Coffee Link cloud (Gigya + Ayla Networks).

Works with Claude Desktop, VS Code Copilot, Cursor, and any other MCP-compatible client.

## Tools

| Tool | Description |
|---|---|
| `get_machine_status` | Current state, active profile, accessory, alarms |
| `get_maintenance_info` | Grounds %, filter %, descale count |
| `get_beverage_counters` | Lifetime counts per drink type |
| `get_profiles` | List user profiles (number + name) configured in the Coffee Link app |
| `power_on` | Power on the machine |
| `power_off` | Power off into standby |
| `get_beverages` | List keys discovered from recipe properties; placeholders and currently unavailable drinks may be included |
| `brew_beverage` | Send a beverage command after checking that machine status is available, ready, and free of blocking alarms. Optional `quantity_ml` overrides the relevant saved recipe volume when supported |
| `stop_beverage` | Cancel current preparation |

Successful command responses confirm submission to the cloud, not that the machine
accepted or completed the action. Quantity limits depend on the machine and recipe;
the machine may reject or adjust a requested quantity. An override is rejected if
it cannot be encoded in the recipe (including certain iced and cold-brew recipes). The
status and accessory checks use the latest cloud data, which may not reflect a
subsequent change on the machine; milk accessory checks cover known recipe keys.

## Barista — MCP App demo (`src/McpBarista`)

A second, standalone MCP server that showcases **[MCP Apps](https://modelcontextprotocol.io/extensions/apps/overview)**
(extension `io.modelcontextprotocol/ui`): it serves an interactive HTML touchscreen of a
simulated coffee machine (`ui://barista/machine`, MIME `text/html;profile=mcp-app`) from
which you can launch beverages directly, without going through the chat.

```sh
dotnet run --project src/McpBarista
```

The server listens on `http://localhost:5200/mcp` (streamable HTTP, matching the `barista`
entry in `.vscode/mcp.json`; override with `--urls`). Ask an MCP Apps-capable client (e.g.
recent VS Code) to *"show the coffee machine"* — the `show_coffee_machine` tool opens the
screen. Tools: `show_coffee_machine`, `barista_brew`, `barista_stop`, `barista_power`,
`barista_refill`, plus the app-only `barista_get_state` used by the UI to poll brewing
progress. The on-screen machine is an in-memory simulation (levels, counters, brew timing) —
no credentials or real hardware required.

### MCP C# SDK 2.x features showcased

Besides MCP Apps, Barista demonstrates features added to the SDK since 1.2. Each one needs a
client that supports it; the server stays usable from clients that do not.

| Feature | Where | What to try |
| --- | --- | --- |
| **Multi Round-Trip Requests** (MRTR) | `barista_brew` | The tool asks the user to confirm before refilling an empty tank or sending a command to the real machine. Works without a session on `2026-07-28` clients. Older clients get an error telling the model to ask in chat and call again with `confirmed: true`. |
| **Tasks** extension | `barista_brew` with `wait: true` | The call returns once the drink is ready, reporting progress. A client that opts into Tasks runs it in the background and polls it; cancelling the task (or the call) stops the brew. Other tools always answer inline. |
| **Skills** extension | `Skills/barista/SKILL.md` | Published as `skill://barista/SKILL.md` through `skills/list` and `skills/get`; it tells an agent how to chain the Barista tools. Add a folder under `Skills/` to publish another skill. |
| **`[McpHeader]`** | `beverageId` of `barista_brew` | `2026-07-28` clients mirror the beverage into an `Mcp-Param-Beverage` HTTP header, next to `Mcp-Method` and `Mcp-Name`. The server rejects a `2026-07-28` call that omits it. |
| **`subscriptions/listen`** | resource `barista://machine/state` | The machine state is readable as JSON. A `2026-07-28` client that lists this URI in `resourceSubscriptions` receives `notifications/resources/updated` on every transition (brew started, finished or stopped, power, refill). |

The server keeps the default stateless HTTP transport. To let clients that still use the
`2025-11-25` handshake see the confirmation dialog, switch to hybrid sessions by setting
`http.SessionMode = HttpServerSessionMode.StatefulForInitializeClients` in the
`WithHttpTransport` callback of `BaristaMcpServer.cs`.

### Optional bridge to the real machine

If the `DELONGHI_EMAIL` and `DELONGHI_PASSWORD` environment variables are set when the
server starts, Barista enables a bridge to the real De'Longhi machine: `barista_brew`,
`barista_stop` and `barista_power` are forwarded to the Coffee Link cloud (same Ayla
client as `src/McpDelonghi`) in addition to updating the simulated screen. Barista menu
ids are mapped to real recipe keys in `DelonghiBridge.BeverageKeyMap` (e.g.
`lungo → long_coffee`, `latte_macchiato → latte_macch`); `ristretto` has no real recipe
and returns an explicit error. Tank levels, refill and brew progress remain simulated.
With the bridge enabled, `barista_brew` asks for confirmation before sending to the real
machine unless the request comes from the on-screen dialog.

Run its tests with `dotnet test tests/McpBarista.Tests/McpBarista.Tests.csproj`.

## Prerequisites

- .NET 11 SDK
- A De'Longhi machine registered in the **De'Longhi Coffee Link** app (Eletta Explore, Dinamica Plus, PrimaDonna Soul, etc.)
- The Coffee Link app **must be closed** when using the MCP server (the app holds an exclusive LAN session while open)

## Setup

### 1. Install

**From NuGet (recommended):**

```sh
dotnet tool install --global AClerbois.MCP.DelonghiConnector
```

**From source:**

```sh
dotnet build src/McpDelonghi/McpDelonghi.csproj -c Release
```

Run the offline tests with `dotnet test tests/McpDelonghi.Tests/McpDelonghi.Tests.csproj`.

### 2. Configure credentials

Set the following environment variables (never commit credentials):

```sh
DELONGHI_EMAIL=your@email.com
DELONGHI_PASSWORD=yourpassword
```

### 3. Add to your MCP client

**Claude Desktop** (`claude_desktop_config.json`) — NuGet install:

```json
{
  "mcpServers": {
    "delonghi": {
      "command": "mcp-delonghi",
      "env": {
        "DELONGHI_EMAIL": "your@email.com",
        "DELONGHI_PASSWORD": "yourpassword"
      }
    }
  }
}
```

**VS Code** (`.vscode/mcp.json`) — NuGet install:

```json
{
  "servers": {
    "delonghi": {
      "type": "stdio",
      "command": "mcp-delonghi",
      "env": {
        "DELONGHI_EMAIL": "your@email.com",
        "DELONGHI_PASSWORD": "yourpassword"
      }
    }
  }
}
```

**VS Code** (`.vscode/mcp.json`) — from source:

```json
{
  "servers": {
    "delonghi": {
      "type": "stdio",
      "command": "dotnet",
      "args": ["run", "--project", "${workspaceFolder}/src/McpDelonghi", "-c", "Release"],
      "env": {
        "DELONGHI_EMAIL": "your@email.com",
        "DELONGHI_PASSWORD": "yourpassword"
      }
    }
  }
}
```

## Protocol notes

Authentication flow: Gigya SSO (EU1) → Ayla Networks IoT.  
Commands use the ECAM binary protocol, CRC-16/SPI-FUJITSU, wrapped in a timestamped Base64 envelope sent to the `app_data_request` Ayla property.

## License

MIT
