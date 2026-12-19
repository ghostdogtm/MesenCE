using Mesen.Config;
using Mesen.Debugger.Labels;
using Mesen.Interop;
using System;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Event viewer: register accesses, IRQ/NMI and other per-frame events with their scanline/cycle.</summary>
public static class McpEventTools
{
	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "get_events", "Lists the events the debugger recorded for the current frame (event viewer): PPU/APU/mapper register reads and writes, IRQ, NMI, breakpoints... with scanline, cycle, PC, address and value. Events of the previous frame that happen after the current position are included only with include_previous_frame.",
			McpArgs.Schema(
				new McpParam("cpu", "string", "CPU to inspect. Defaults to the main CPU."),
				new McpParam("limit", "integer", "Maximum events to return (1-2000, default 200)."),
				new McpParam("type", "string", "Only this event type: Register, Nmi, Irq, Breakpoint, BgColorChange, SpriteZeroHit, DmcDmaRead, DmaRead."),
				new McpParam("include_previous_frame", "boolean", "Also return events of the previous frame (default false).")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				long limit = args.GetInt("limit", 200);
				if(limit < 1 || limit > 2000) {
					throw new McpToolException("'limit' must be between 1 and 2000.");
				}
				DebugEventType? typeFilter = null;
				if(args.Has("type")) {
					string t = args.GetString("type");
					if(!Enum.TryParse(t, true, out DebugEventType parsed)) {
						throw new McpToolException("Unknown event type '" + t + "'. Valid: " + string.Join(", ", Enum.GetNames<DebugEventType>()) + ".");
					}
					typeFilter = parsed;
				}
				bool includePrev = args.GetBool("include_previous_frame", false);

				ApplyConfig(cpu);
				DebugApi.TakeEventSnapshot(cpu, false);
				DebugEventInfo[] events = DebugApi.GetDebugEvents(cpu);

				JsonArray list = new();
				int matched = 0;
				foreach(DebugEventInfo e in events) {
					bool prev = e.Flags.HasFlag(EventFlags.PreviousFrame);
					if((prev && !includePrev) || (typeFilter.HasValue && e.Type != typeFilter.Value)) {
						continue;
					}
					matched++;
					if(list.Count >= limit) {
						continue;
					}
					bool rw = e.Flags.HasFlag(EventFlags.ReadWriteOp);
					JsonObject o = new() {
						["type"] = e.Type.ToString(),
						["scanline"] = e.Scanline,
						["cycle"] = e.Cycle,
						["pc"] = "0x" + e.ProgramCounter.ToString("X"),
						["previous_frame"] = prev
					};
					if(rw) {
						o["operation"] = e.Operation.Type.ToString();
						o["address"] = "0x" + e.Operation.Address.ToString("X");
						o["memory_type"] = e.Operation.MemType.ToString();
						o["value"] = e.Operation.Value;
						string reg = e.GetRegisterName();
						if(reg.Length > 0) {
							o["register"] = reg;
						}
						CodeLabel? label = LabelManager.GetLabel(new AddressInfo() { Address = (int)e.Operation.Address, Type = e.Operation.MemType });
						if(label != null) {
							o["label"] = label.Label;
						}
					}
					if(e.Type == DebugEventType.Breakpoint) {
						o["breakpoint_id"] = e.BreakpointId;
					}
					list.Append(o);
				}
				return McpToolResult.Json(new JsonObject {
					["cpu"] = cpu.ToString(),
					["frame"] = EmuApi.GetFrameCount(),
					["total_events"] = matched,
					["returned"] = list.Count,
					["events"] = list
				});
			});
	}

	//Which categories are recorded/visible comes from the event viewer settings (all on by default)
	private static void ApplyConfig(CpuType cpu)
	{
		EventViewerConfig cfg = ConfigManager.Config.Debug.EventViewer;
		switch(cpu) {
			case CpuType.Snes: DebugApi.SetEventViewerConfig(cpu, cfg.SnesConfig.ToInterop()); break;
			case CpuType.Nes: DebugApi.SetEventViewerConfig(cpu, cfg.NesConfig.ToInterop()); break;
			case CpuType.Gameboy: DebugApi.SetEventViewerConfig(cpu, cfg.GbConfig.ToInterop()); break;
			case CpuType.Gba: DebugApi.SetEventViewerConfig(cpu, cfg.GbaConfig.ToInterop()); break;
			case CpuType.Pce: DebugApi.SetEventViewerConfig(cpu, cfg.PceConfig.ToInterop()); break;
			case CpuType.Sms: DebugApi.SetEventViewerConfig(cpu, cfg.SmsConfig.ToInterop()); break;
			case CpuType.Ws: DebugApi.SetEventViewerConfig(cpu, cfg.WsConfig.ToInterop()); break;
			default: throw new McpToolException(cpu + " has no event viewer.");
		}
	}
}
