using Mesen.Debugger.Labels;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Mesen.Mcp;

/// <summary>MCP resources (documents an agent can read) and prompts (ready-made task descriptions).</summary>
public static class McpContent
{
	public static void RegisterAll(McpServer server)
	{
		server.RegisterResource(new McpResource {
			Uri = "mesen://guide", Name = "MesenCE guide", MimeType = "text/markdown",
			Description = "How the emulator is driven through MCP: execution model, typical loops, which tools avoid the slow debugger.",
			Reader = () => Guide
		});
		server.RegisterResource(new McpResource {
			Uri = "mesen://status", Name = "Emulator status", MimeType = "application/json",
			Description = "The same as the get_status tool: ROM, console, paused, frame counter and the watch list.",
			Reader = () => McpTools.BuildStatus().ToJsonString()
		});
		server.RegisterResource(new McpResource {
			Uri = "mesen://buttons", Name = "Controller buttons", MimeType = "text/markdown",
			Description = "Button names accepted by set_input / run_until and what they press on each console.",
			Reader = () => Buttons
		});
		server.RegisterResource(new McpResource {
			Uri = "mesen://labels", Name = "Labels", MimeType = "text/plain",
			Description = "All labels of the running game in the Mesen label file (.mlb) format, one per line.",
			Reader = ReadLabels
		});

		server.RegisterPrompt(new McpPrompt {
			Name = "find_ram_value",
			Description = "Find the RAM address where the game keeps a value (lives, health, score, position...).",
			Arguments = new[] { new McpPromptArgument("what", "What to look for, e.g. 'the number of lives'", true) },
			Builder = a => $"""
				Find the RAM address where the loaded game stores {a["what"]}.

				1. Call memory_search_start on the console's RAM (see list_memory_types; e.g. NesInternalRam). Use size 2 for 16-bit values.
				2. Change the value in the game: play with set_input / run_frames (lose a life, take damage, move...).
				3. Call memory_search_filter with op=decreased/increased/changed (add by=N when you know the exact change) or unchanged while the value stays the same, or op=eq with value=N when you can read the number from the screen.
				4. Repeat 2-3 until a handful of candidates is left (memory_search_results shows them).
				5. Confirm: write_memory a new value and check that the game reacts (screenshot), then name it with set_label and watch it with set_watch.
				"""
		});
		server.RegisterPrompt(new McpPrompt {
			Name = "playtest",
			Description = "Play the game towards a goal and report what happened.",
			Arguments = new[] { new McpPromptArgument("goal", "What to achieve, e.g. 'reach the end of level 1'", true) },
			Builder = a => $"""
				Play the loaded game to achieve: {a["goal"]}.

				- Read mesen://guide and mesen://buttons first.
				- Use set_watch on the RAM values that matter (position, lives, score) so every reply shows them. If you do not know the addresses, use the find_ram_value prompt.
				- Move with set_input sequence (several button steps in one call) and run_until (run until a watched value reaches a threshold, with max_frames as a safety limit).
				- Check the picture with screenshot, or with get_screen_text / get_screen_hash when images are inconvenient.
				- Use save_state slot=... before risky moves and load_state slot=... to retry.
				- Stop and report when the goal is reached or after a reasonable number of attempts; say what worked and what did not.
				"""
		});
		server.RegisterPrompt(new McpPrompt {
			Name = "analyze_routine",
			Description = "Explain what the code at an address does.",
			Arguments = new[] { new McpPromptArgument("address", "Address or label of the routine, e.g. '$C020' or 'nmi'", true) },
			Builder = a => $"""
				Explain what the routine at {a["address"]} does.

				1. disassemble it (rows 40+) and follow the jumps/calls with further disassemble calls.
				2. Run it: set_breakpoint at the address, run_until_break, then step through it and read get_cpu_state / read_memory to see how registers and memory change. Use trace_start / trace_get for longer runs.
				3. Name what you learn with set_label (routines, variables) and add comments.
				4. Summarize: inputs, outputs, side effects, which RAM variables it reads and writes.
				"""
		});
	}

	private static string ReadLabels()
	{
		if(!Mesen.Interop.EmuApi.IsRunning()) {
			return "";
		}
		StringBuilder sb = new();
		foreach(CodeLabel label in LabelManager.GetAllLabels().OrderBy(l => l.MemoryType).ThenBy(l => l.Address)) {
			sb.Append(label.ToString()).Append('\n');
		}
		return sb.ToString();
	}

	private const string Guide = """
		# MesenCE through MCP

		**Execution model.** The emulator is paused between calls. `run_frames` advances an exact number of frames; `set_input`
		(with `sequence`) and `run_until` also run frames and pause again. `resume` lets it run freely.

		**Playing.** Hold buttons with `set_input` (one call can carry a whole `sequence` of `{buttons, frames}` steps).
		`run_until` runs at full speed until memory conditions are true (`max_frames` is the safety limit).
		`set_watch` lists RAM values that are added to every status reply, so you see the game state without extra calls.

		**Finding data.** `search_bytes` finds a byte pattern (`A9 ?? 8D 00 20`, `??` = any byte) or text in any memory type;
		`memory_snapshot` + `memory_diff` show which bytes changed between two moments; `run_frames` with `capture_every=N` returns one grid image of several frames.
		Long calls stop by themselves after 50 s (`stopped_by=timeout`): call again to continue.

		**Finding addresses.** `memory_search_start` / `memory_search_filter` / `memory_search_results` work like a cheat finder.
		`save_state slot=name` / `load_state slot=name` keep states in memory to try something and go back.

		**Seeing the screen.** `screenshot` returns an image; `get_screen_text` returns the visible tile grid as text
		(add a .tbl file to read menus); `get_screen_hash` tells cheaply whether the picture changed.
		`screenshot` accepts `crop` and `scale` (smaller image = fewer tokens); `run_until` with `screen_changed` waits for a screen transition.
		`run_frames`/`run_until`/`set_input` accept `max_ms`; `batch` runs several tool calls in one request.

		**Debugging.** Disassembly, breakpoints, stepping, tracing, labels and Lua need the debugger, which is started on demand and
		makes emulation slower. Playing (input, RAM reads/writes by memory type such as NesInternalRam, watch, run_until, memory search,
		state slots, screenshots, hashes) does not start it. CPU address spaces of the main CPU (NesMemory, SnesMemory...) work without it
		for RAM and mapped ROM (memory_search needs the raw RAM types); registers, open bus and other CPUs start it.

		**Documentation.** `read_doc` (start with `README.md`) and `search_docs {query}` serve the knowledge base: Lua API reference, debugger expression syntax,
		per-console memory maps and recipes. The same pages are the resources `mesen://docs/...`.

		Prompts: `find_ram_value`, `playtest`, `analyze_routine`. Resources: `mesen://status`, `mesen://buttons`, `mesen://labels`, `mesen://docs`.
		""";

	private const string Buttons = """
		# Buttons

		set_input / run_until accept: a, b, x, y, l, r, u, d, up, down, left, right, select, start.
		They are mapped to the buttons the console's controller has:

		| Name | Pressed on |
		|---|---|
		| up, down, left, right | D-pad |
		| a, b | NES/SNES/GB/GBA A and B. SMS/GG: a = button 2, b = button 1. PC Engine: a = I, b = II |
		| x, y, l, r | SNES (and GBA l, r) |
		| select | Select (PC Engine: Select). Other consoles: the closest equivalent |
		| start | Start (PC Engine: Run) |
		| u, d | Extra buttons of consoles with a second D-pad row (e.g. WonderSwan Y pad) |

		Buttons a console does not have are ignored. `port` (0 = player 1) chooses the controller.
		""";
}
