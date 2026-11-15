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
