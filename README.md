# Civil 3D MCP

An MCP server that lets Claude work inside a running Civil 3D. Claude writes Civil 3D .NET API code, a small bridge plug-in runs it in your open drawing, and the result comes back to the chat. That covers anything the API can do: report surfaces, alignments, profiles, corridors and pipe networks, check levels and slopes, create COGO points, build surfaces and export tables.

One install covers every Civil 3D on your PC, from 2020 to 2027.

## What you need

- Windows 10 or 11
- Civil 3D 2020 or newer
- [Claude Desktop](https://claude.ai/download)

## Install

**Option 1: one command.** Close Civil 3D, open PowerShell and paste:

```powershell
powershell -ExecutionPolicy ByPass -c "irm https://raw.githubusercontent.com/Abdelrahman-Eissawy/civil3d-mcp/main/install.ps1 | iex"
```

**Option 2: double-click.** Click **Code > Download ZIP** on this page, unzip it, close Civil 3D, and double-click `install.bat`.

Both do the same thing:

1. Install [uv](https://docs.astral.sh/uv/) if you don't have it (it sets up Python for you).
2. Copy the files to `C:\Users\<you>\mcp-servers\civil3d-mcp`.
3. Copy the bridge plug-in to `%APPDATA%\Autodesk\ApplicationPlugins\Civil3DMcpBridge.bundle`. Civil 3D loads it by itself at startup and picks the build for its version.
4. Add the server to Claude Desktop's `claude_desktop_config.json`. Your old config is backed up next to it first.

Then:

1. Start Civil 3D. If it asks whether to load `Civil3DMcpBridge`, choose **Always Load**. Type `MCPBRIDGE` to check: it answers `listening on 127.0.0.1:<port>`.
2. Quit Claude Desktop fully (right-click its icon near the clock and choose Quit) and open it again.

## Try it

Open a drawing and ask:

> Check the Civil 3D connection. Then list every surface with its minimum and maximum elevation and area, and every alignment with its length and its profiles. Don't change anything.

> On alignment "Road A", report the design profile level every 20 m and flag any grade steeper than 8%.

## Tools

| Tool | What it does |
|---|---|
| `c3d_status` | Bridge and AutoCAD version, open drawings, and which C# version scripts must use |
| `c3d_exec_csharp` | Runs C# inside Civil 3D on the main thread, with the active drawing locked, and returns the result |
| `c3d_job` | Gets the result of a long run that was still working |

## Which Civil 3D versions

| Civil 3D | Runs on | Plug-in build | Script language |
|---|---|---|---|
| 2020 to 2024 | .NET Framework 4.8 | `Contents/net48` | C# 5 (built-in compiler, nothing extra shipped) |
| 2025, 2026 | .NET 8 | `Contents/net8` | Modern C# (Roslyn) |
| 2027 | .NET 10 | `Contents/net10` | Modern C# (Roslyn) |

## Safety

- The bridge listens on `127.0.0.1` only, so nothing outside your PC can reach it, and every request needs a token stored in your own user profile (`%APPDATA%\Civil3DMcpBridge`).
- Claude can change your drawing. Work on a copy first, ask it to report before it changes anything, and check the result. You sign the drawing, not the AI.

## Build it yourself

The compiled plug-in is in `bundle`. To rebuild it you need the .NET 10 SDK:

```
cd src/Civil3DMcpBridge
dotnet build -c Release -p:Flavor=net48 -o ../../bundle/Civil3DMcpBridge.bundle/Contents/net48
dotnet build -c Release -p:Flavor=net8  -o ../../bundle/Civil3DMcpBridge.bundle/Contents/net8
dotnet build -c Release -p:Flavor=net10 -o ../../bundle/Civil3DMcpBridge.bundle/Contents/net10
```

The AutoCAD API references come from the `AutoCAD.NET` NuGet packages, so you don't need Civil 3D installed to build.

## Uninstall

Delete `%APPDATA%\Autodesk\ApplicationPlugins\Civil3DMcpBridge.bundle`, remove the `"civil3d"` entry from `claude_desktop_config.json`, and delete `C:\Users\<you>\mcp-servers\civil3d-mcp`.

## License

MIT
