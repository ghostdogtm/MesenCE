# MesenCE – notes for AI assistants

## Testing rule for MCP changes

Every change to `UI/Mcp/` (new/changed tool, protocol behaviour, transport, GUI host, config) must ship with the
minimum tests that cover it, and both suites must pass before the work is called done:

1. **Protocol / argument handling** → xunit unit tests in `Tests/Mcp/` (`McpServerTests.cs`, `McpArgsTests.cs`).
   Only `McpServer.cs` and `McpArgs.cs` are linked into that project, so keep them free of core / Avalonia / interop
   dependencies (use `McpServer.VersionProvider`-style injection, not direct `EmuApi` calls).
2. **Tools that touch the emulator, transports, auth** → add checks to `Tests/Mcp/Run-IntegrationTests.ps1`.
   Minimum per new tool: one success case, one error case (bad/missing argument or no ROM), and any state it must leave
   behind (e.g. emulator paused afterwards). Bug fixes get a regression check that fails without the fix.

Run them:

```powershell
dotnet test Tests\Mcp\Mesen.Mcp.Tests.csproj
powershell -NoProfile -ExecutionPolicy Bypass -File Tests\Mcp\Run-IntegrationTests.ps1   # needs a built Release (see MCP.md)
```

If a change cannot be covered automatically (e.g. Preferences UI layout), say so explicitly in the final report and
describe how it was checked manually.

## Agent documentation (`docs/agents/`)

The knowledge base for AI agents is embedded into the executable and served by the MCP server (`read_doc`, `search_docs`, `mesen://docs`).
When you add or change an MCP tool/argument, a Lua API function, an expression token or a console's memory types, regenerate the generated parts:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File docs\agents\tools\Generate-AgentDocs.ps1   # needs a built Release
```

Edit only handwritten pages by hand (`README.md`, `recipes.md`, `lua-guide.md`, `expressions.md`, the text above "Generated facts" in `consoles/*.md`);
the integration suite runs the generator with `-Check` and executes every ```lua block tagged `-- test:nes`. New docs pages are picked up automatically (rebuild the UI).

## Building (Windows)

C++ core: `MSBuild.exe InteropDLL\InteropDLL.vcxproj -p:Configuration=Release -p:Platform=x64 -p:SolutionDir=E:\silver\dev\MesenCE\`
C# UI: `dotnet build UI\UI.csproj -c Release -p:Platform=x64 -p:SolutionDir=E:\silver\dev\MesenCE\`
`SolutionDir` (with trailing backslash) is mandatory, otherwise output goes to the wrong folder.
