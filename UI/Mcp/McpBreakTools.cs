using Avalonia.Threading;
using Mesen.Debugger;
using Mesen.Interop;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;
using System.Threading;

namespace Mesen.Mcp;

/// <summary>CPU state, stepping, breakpoints and "run until break" tools.</summary>
public static class McpBreakTools
{
	private sealed class McpBreakpoint
	{
		public int Id;
		public CpuType Cpu;
		public MemoryType MemType;
		public BreakpointTypeFlags Type;
		public int Start;
		public int End;
		public string Condition = "";
		public bool Enabled = true;
		public Breakpoint? Gui; //set when running inside the GUI: owned by BreakpointManager
	}

	//Candidate register names for the expression evaluator; names that a CPU doesn't know are skipped
	private static readonly string[] _registerNames = {
		//Union of the register tokens of all CPUs (see Core/Debugger/ExpressionEvaluator.*.cpp)
		"PC", "SP", "A", "X", "Y", "PS", "D", "DB", "F", "B", "C", "E", "H", "L", "AF", "BC", "DE", "HL", "I", "R", "IX", "IY",
		"R0", "R1", "R2", "R3", "R4", "R5", "R6", "R7", "R8", "R9", "R10", "R11", "R12", "R13", "R14", "R15", "LR", "CPSR",
		"SRCREG", "DSTREG", "SFR", "PBR", "ROMBR", "RAMBR",
		"AX", "BX", "CX", "DX", "AL", "BL", "CL", "DL", "AH", "BH", "CH", "DH", "CS", "DS", "ES", "SS", "SI", "DI", "BP", "IP",
		"TR", "TRB", "RP", "DP", "DR", "SR", "K", "M", "N", "MULT", "MDR", "MAR", "DPR", "P", "PB"
	};

	private static readonly List<McpBreakpoint> _breakpoints = new();
	private static int _nextId = 1;
	//Ids of label asserts sent to the core (kept apart from MCP breakpoint ids)
	private const int AssertIdBase = 1_000_000;

	public static int Count { get { lock(_breakpoints) { return _breakpoints.Count; } } }

	public static void RegisterAll(McpServer server)
	{
		McpTools.Add(server, "get_cpu_state", "Returns the CPU registers (the ones the debugger expression evaluator knows) and the current break state.",
			McpArgs.Schema(new McpParam("cpu", "string", "CPU name. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				JsonObject regs = new();
				foreach(string name in _registerNames) {
					long value = DebugApi.EvaluateExpression(name, cpu, out EvalResultType type, false);
					if(type == EvalResultType.Numeric) {
						regs[name] = "0x" + value.ToString("X");
					}
				}
				return McpToolResult.Json(new JsonObject { ["cpu"] = cpu.ToString(), ["registers"] = regs });
			});

		McpTools.Add(server, "step", "Executes instructions / scanlines / frames with the debugger and returns where execution stopped.",
			McpArgs.Schema(
				new McpParam("count", "integer", "How many steps (default 1)."),
				new McpParam("type", "string", "step (default), over, out, cycle, ppu_cycle, scanline, frame, nmi, irq."),
				new McpParam("cpu", "string", "CPU name. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				int count = (int)Math.Clamp(args.GetInt("count", 1), 1, 1000000);
				StepType type = args.GetString("type", "step").ToLowerInvariant() switch {
					"step" => StepType.Step,
					"over" => StepType.StepOver,
					"out" => StepType.StepOut,
					"cycle" => StepType.CpuCycleStep,
					"ppu_cycle" => StepType.PpuStep,
					"scanline" => StepType.PpuScanline,
					"frame" => StepType.PpuFrame,
					"nmi" => StepType.RunToNmi,
					"irq" => StepType.RunToIrq,
					_ => throw new McpToolException("Unknown step type. Use step, over, out, cycle, ppu_cycle, scanline, frame, nmi or irq.")
				};
				BreakEvent? evt = RunUntilBreak(() => DebugApi.Step(cpu, count, type), 30000);
				return BreakResult(cpu, evt);
			});

		McpTools.Add(server, "run_until_break", "Resumes emulation until a breakpoint (or other break condition) is hit, or the timeout expires. The emulator is paused again afterwards.",
			McpArgs.Schema(
				new McpParam("timeout_ms", "integer", "Maximum wall-clock time to run (default 10000, max 600000)."),
				new McpParam("cpu", "string", "CPU name used for the reported state. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				int timeout = (int)Math.Clamp(args.GetInt("timeout_ms", 10000), 100, 600000);
				BreakEvent? evt = RunUntilBreak(() => {
					DebugApi.ResumeExecution();
					EmuApi.Resume();
				}, timeout);
				return BreakResult(cpu, evt);
			});

		McpTools.Add(server, "set_breakpoint", "Adds a breakpoint. Returns its id.",
			McpArgs.Schema(
				new McpParam("address", "integer", "Start address in the CPU address space.", true),
				new McpParam("end_address", "integer", "End address for a range (default: same as address)."),
				new McpParam("type", "string", "Any of 'r', 'w', 'x' combined, e.g. \"x\" (default) or \"rw\"."),
				new McpParam("condition", "string", "Optional debugger expression that must be true, e.g. \"A == $10\"."),
				new McpParam("cpu", "string", "CPU name. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				int start = (int)args.GetUInt("address");
				int end = args.Has("end_address") ? (int)args.GetUInt("end_address") : start;
				BreakpointTypeFlags flags = BreakpointTypeFlags.None;
				foreach(char c in args.GetString("type", "x").ToLowerInvariant()) {
					flags |= c switch {
						'r' => BreakpointTypeFlags.Read,
						'w' => BreakpointTypeFlags.Write,
						'x' => BreakpointTypeFlags.Execute,
						_ => throw new McpToolException("Breakpoint type may only contain the letters r, w and x.")
					};
				}
				McpBreakpoint bp;
				lock(_breakpoints) {
					bp = new McpBreakpoint {
						Id = _nextId++, Cpu = cpu, MemType = cpu.ToMemoryType(), Type = flags,
						Start = start, End = Math.Max(start, end), Condition = args.GetString("condition", "")
					};
					_breakpoints.Add(bp);
					if(McpGuiHost.IsGui) {
						//Inside the GUI the debugger windows own the core breakpoint list, so go through BreakpointManager
						bp.Gui = new Breakpoint {
							CpuType = cpu, MemoryType = bp.MemType, StartAddress = (uint)bp.Start, EndAddress = (uint)bp.End,
							BreakOnRead = flags.HasFlag(BreakpointTypeFlags.Read),
							BreakOnWrite = flags.HasFlag(BreakpointTypeFlags.Write),
							BreakOnExec = flags.HasFlag(BreakpointTypeFlags.Execute),
							Condition = bp.Condition
						};
						Dispatcher.UIThread.Invoke(() => {
							BreakpointManager.AddCpuType(cpu);
							BreakpointManager.AddBreakpoint(bp.Gui);
						});
					} else {
						Apply();
					}
				}
				return McpToolResult.Json(Describe(bp));
			});

		McpTools.Add(server, "remove_breakpoint", "Removes a breakpoint by id (use id -1 to remove all).",
			McpArgs.Schema(new McpParam("id", "integer", "Breakpoint id from set_breakpoint / list_breakpoints.", true)),
			args => {
				McpEmulation.EnsureDebugger();
				int id = (int)args.GetInt("id");
				lock(_breakpoints) {
					List<McpBreakpoint> toRemove = _breakpoints.Where(b => id < 0 || b.Id == id).ToList();
					int removed = toRemove.Count;
					if(removed == 0 && id >= 0) {
						throw new McpToolException($"No breakpoint with id {id}.");
					}
					_breakpoints.RemoveAll(b => toRemove.Contains(b));
					if(McpGuiHost.IsGui) {
						Breakpoint[] guiBps = toRemove.Where(b => b.Gui != null).Select(b => b.Gui!).ToArray();
						Dispatcher.UIThread.Invoke(() => BreakpointManager.RemoveBreakpoints(guiBps));
					} else {
						Apply();
					}
					return McpToolResult.Text($"Removed {removed} breakpoint(s).");
				}
			});

		McpTools.Add(server, "list_breakpoints", "Lists the breakpoints set through this MCP server.",
			McpArgs.Schema(), _ => {
				JsonArray list = new();
				lock(_breakpoints) {
					foreach(McpBreakpoint bp in _breakpoints) {
						list.Append(Describe(bp));
					}
				}
				return McpToolResult.Json(new JsonObject { ["breakpoints"] = list });
			});

		McpTools.Add(server, "get_callstack", "Returns the CPU call stack (most recent frame first).",
			McpArgs.Schema(new McpParam("cpu", "string", "CPU name. Defaults to the main CPU.")),
			args => {
				McpEmulation.EnsureDebugger();
				CpuType cpu = McpDebugTools.ParseCpu(args);
				JsonArray frames = new();
				foreach(StackFrameInfo f in DebugApi.GetCallstack(cpu)) {
					frames.Append(new JsonObject {
						["source"] = "0x" + f.Source.ToString("X"),
						["target"] = "0x" + f.Target.ToString("X"),
						["return"] = "0x" + f.Return.ToString("X"),
						["flags"] = f.Flags.ToString()
					});
				}
				return McpToolResult.Json(new JsonObject { ["cpu"] = cpu.ToString(), ["frames"] = frames });
			});
	}

	private static JsonObject Describe(McpBreakpoint bp)
	{
		return new JsonObject {
			["id"] = bp.Id,
			["cpu"] = bp.Cpu.ToString(),
			["start"] = "0x" + bp.Start.ToString("X"),
			["end"] = "0x" + bp.End.ToString("X"),
			["type"] = bp.Type.ToString(),
			["condition"] = bp.Condition
		};
	}

	/// <summary>Headless: the core drops its breakpoints when the debugger restarts (new ROM, lazy start); put ours back.</summary>
	public static void Reapply()
	{
		if(McpGuiHost.IsGui) {
			return; //BreakpointManager owns the list in GUI mode and reapplies it itself
		}
		lock(_breakpoints) {
			if(_breakpoints.Count > 0 || BreakpointManager.Asserts.Count > 0) {
				Apply();
			}
		}
	}

	private static void Apply()
	{
		HashSet<CpuType> cpus = EmuApi.GetRomInfo().CpuTypes.ToHashSet();
		InteropBreakpoint[] bps = _breakpoints.Where(b => cpus.Contains(b.Cpu)).Select(b => {
			InteropBreakpoint ib = new() {
				Id = b.Id, CpuType = b.Cpu, MemoryType = b.MemType, Type = b.Type,
				StartAddress = b.Start, EndAddress = b.End, Enabled = b.Enabled, Condition = new byte[1000]
			};
			byte[] cond = Encoding.UTF8.GetBytes(b.Condition.Replace("\r", " ").Replace("\n", " ").Trim());
			Array.Copy(cond, ib.Condition, Math.Min(cond.Length, 999));
			return ib;
		}).Concat(
			//assert(...) comments of labels: BreakpointManager.SetBreakpoints sends them too, keep them when replacing the list
			BreakpointManager.Asserts.Where(a => cpus.Contains(a.CpuType)).Select((a, i) => a.ToInteropBreakpoint(AssertIdBase + i))
		).ToArray();
		DebugApi.SetBreakpoints(bps, (uint)bps.Length);
	}

	private static McpToolResult BreakResult(CpuType cpu, BreakEvent? evt)
	{
		uint pc = DebugApi.GetProgramCounter(cpu, false);
		JsonObject result = new() {
			["stopped_by"] = evt == null ? "timeout" : evt.Value.Source.ToString(),
			["cpu"] = cpu.ToString(),
			["pc"] = "0x" + pc.ToString("X")
		};
		if(evt != null && evt.Value.Source == BreakSource.Breakpoint) {
			DescribeHit(result, evt.Value.BreakpointId);
		}
		return McpToolResult.Json(result);
	}

	/// <summary>
	/// The core reports its own breakpoint index: translate it to the MCP breakpoint id, or say that a label assert
	/// (or, in the GUI, a breakpoint of the debugger windows) stopped execution.
	/// </summary>
	private static void DescribeHit(JsonObject result, int coreId)
	{
		Breakpoint? assert = null;
		if(McpGuiHost.IsGui) {
			Breakpoint? gui = Dispatcher.UIThread.Invoke(() => BreakpointManager.GetBreakpointById(coreId));
			McpBreakpoint? mcp;
			lock(_breakpoints) {
				mcp = gui == null ? null : _breakpoints.FirstOrDefault(b => b.Gui == gui);
			}
			if(mcp != null) {
				result["breakpoint_id"] = mcp.Id;
				return;
			} else if(gui?.IsAssert == true) {
				assert = gui;
			} else {
				result["breakpoint_id"] = null; //set in the debugger window, not through MCP
				return;
			}
		} else if(coreId >= AssertIdBase) {
			HashSet<CpuType> cpus = EmuApi.GetRomInfo().CpuTypes.ToHashSet();
			assert = BreakpointManager.Asserts.Where(a => cpus.Contains(a.CpuType)).ElementAtOrDefault(coreId - AssertIdBase);
		} else {
			result["breakpoint_id"] = coreId;
			return;
		}
		result["assert"] = true;
		if(assert != null) {
			//LabelManager stores the assert as "!(condition)": report the condition as written in the label comment
			string cond = assert.Condition;
			result["condition"] = cond.StartsWith("!(") && cond.EndsWith(")") ? cond[2..^1] : cond;
		}
	}

	/// <summary>
	/// Starts an action that resumes execution and waits for the next CodeBreak notification (no polling).
	/// On timeout the emulator is paused, which also produces a break in the debugger.
	/// </summary>
	private static BreakEvent? RunUntilBreak(Action start, int timeoutMs)
	{
		using ManualResetEventSlim done = new(false);
		BreakEvent captured = default;

		using NotificationListener listener = new();
		listener.OnNotification += (NotificationEventArgs e) => {
			if(e.NotificationType == ConsoleNotificationType.CodeBreak) {
				captured = Marshal.PtrToStructure<BreakEvent>(e.Parameter);
				done.Set();
			}
		};

		start();
		//Polled in slices so that a client cancel (notifications/cancelled) ends the wait early
		bool hit = false;
		System.Diagnostics.Stopwatch sw = System.Diagnostics.Stopwatch.StartNew();
		while(!(hit = done.Wait(25))) {
			McpServer.ReportProgress(sw.ElapsedMilliseconds, timeoutMs, "running");
			if(McpServer.CancelRequested || sw.ElapsedMilliseconds >= timeoutMs) {
				break;
			}
		}
		if(!hit) {
			EmuApi.Pause();
			done.Wait(2000);
			return null;
		}
		return captured;
	}
}

