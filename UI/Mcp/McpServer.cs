using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>
/// Minimal MCP (Model Context Protocol) server core: JSON-RPC 2.0 dispatch + tool registry.
/// Written without reflection (only JsonNode) so that it stays NativeAOT-compatible.
/// Transport-agnostic: see McpHttpTransport / McpStdioTransport.
/// </summary>
public sealed class McpServer
{
	public const string ServerName = "mesence";
	private static readonly string[] SupportedProtocolVersions = { "2025-11-25", "2025-06-18", "2025-03-26", "2024-11-05" };

	/// <summary>Optional filter: tools for which it returns false are hidden and cannot be called.</summary>
	public Func<string, bool>? ToolFilter { get; set; }

	private readonly Dictionary<string, McpTool> _tools = new();
	private readonly List<McpTool> _toolOrder = new();

	//Tool calls are serialized: an agent drives a single emulator, and step/resume/run_frames must not race each other.
	//Static: the GUI host replaces its server when the settings change, and a call still running on the old server
	//must not overlap with calls on the new one.
	private static readonly object _callLock = new();

	//notifications/cancelled: set while the call with that request id runs. Long tools (run_frames, run_until...) poll it.
	private static readonly object _cancelSync = new();
	private static readonly HashSet<string> _cancelledIds = new();
	private static string? _currentCallId;
	private static volatile bool _cancelRequested;

	/// <summary>True when the client cancelled the tool call that is running now (notifications/cancelled).</summary>
	public static bool CancelRequested => _cancelRequested;

	/// <summary>Held while a tool runs; background maintenance takes it to avoid racing with tool calls.</summary>
	public object CallLock => _callLock;

	/// <summary>Environment.TickCount64 of the last finished tool call.</summary>
	public static long LastCallTick { get; private set; } = Environment.TickCount64;

	public void Register(McpTool tool)
	{
		if(_tools.TryGetValue(tool.Name, out McpTool? existing)) {
			//Re-registering a name replaces the tool instead of listing it twice
			_toolOrder[_toolOrder.IndexOf(existing)] = tool;
		} else {
			_toolOrder.Add(tool);
		}
		_tools[tool.Name] = tool;
	}

	private readonly Dictionary<string, McpResource> _resources = new();
	private readonly List<McpResource> _resourceOrder = new();
	private readonly Dictionary<string, McpPrompt> _prompts = new();
	private readonly List<McpPrompt> _promptOrder = new();

	/// <summary>Adds a read-only document the agent can fetch with resources/read (guides, current state...).</summary>
	public void RegisterResource(McpResource resource)
	{
		if(_resources.TryGetValue(resource.Uri, out McpResource? existing)) {
			_resourceOrder[_resourceOrder.IndexOf(existing)] = resource;
		} else {
			_resourceOrder.Add(resource);
		}
		_resources[resource.Uri] = resource;
	}

	/// <summary>Adds a prompt template (a ready-made task description the user can pick in the client).</summary>
	public void RegisterPrompt(McpPrompt prompt)
	{
		if(_prompts.TryGetValue(prompt.Name, out McpPrompt? existing)) {
			_promptOrder[_promptOrder.IndexOf(existing)] = prompt;
		} else {
			_promptOrder.Add(prompt);
		}
		_prompts[prompt.Name] = prompt;
	}

	/// <summary>Handles one JSON-RPC message. Returns the response body, or null when no response must be sent (notifications).</summary>
	/// <param name="body">The JSON-RPC message.</param>
	/// <param name="notify">Where to write notifications (e.g. progress) produced while this request runs; null = they are dropped.</param>
	public string? HandleMessage(string body, Action<string>? notify = null)
	{
		JsonNode? node;
		try {
			node = JsonNode.Parse(body);
		} catch(JsonException) {
			return ErrorResponse(null, -32700, "Parse error");
		}

		if(node is not JsonObject request) {
			return ErrorResponse(null, -32600, "Invalid request");
		}

		JsonNode? id = request["id"]?.DeepClone();
		bool isNotification = !request.ContainsKey("id");

		string? method = null;
		try {
			method = request["method"]?.GetValue<string>();
		} catch(InvalidOperationException) { }

		if(method == null) {
			//Responses sent by the client (to server requests) are ignored
			return isNotification ? null : ErrorResponse(id, -32600, "Missing method");
		}

		if(isNotification) {
			if(method == "notifications/cancelled") {
				HandleCancelled(request["params"] as JsonObject);
			}
			//notifications/initialized etc. - nothing to do
			return null;
		}

		JsonObject parameters = request["params"] as JsonObject ?? new JsonObject();

		try {
			JsonNode result = method switch {
				"initialize" => Initialize(parameters),
				"ping" => new JsonObject(),
				"tools/list" => ListTools(),
				"tools/call" => CallTool(parameters, id, notify),
				"resources/list" => ListResources(),
				"resources/templates/list" => new JsonObject { ["resourceTemplates"] = new JsonArray() },
				"resources/read" => ReadResource(parameters),
				"prompts/list" => ListPrompts(),
				"prompts/get" => GetPrompt(parameters),
				_ => throw new McpProtocolException(-32601, "Method not found: " + method)
			};
			return Response(id, result);
		} catch(McpProtocolException ex) {
			return ErrorResponse(id, ex.Code, ex.Message);
		} catch(Exception ex) {
			return ErrorResponse(id, -32603, ex.Message);
		}
	}

	private JsonNode Initialize(JsonObject parameters)
	{
		string? requested = null;
		try {
			requested = parameters["protocolVersion"]?.GetValue<string>();
		} catch(InvalidOperationException) { }

		string version = requested != null && SupportedProtocolVersions.Contains(requested) ? requested : SupportedProtocolVersions[0];

		JsonObject capabilities = new() { ["tools"] = new JsonObject { ["listChanged"] = false } };
		if(_resourceOrder.Count > 0) {
			capabilities["resources"] = new JsonObject { ["subscribe"] = false, ["listChanged"] = false };
		}
		if(_promptOrder.Count > 0) {
			capabilities["prompts"] = new JsonObject { ["listChanged"] = false };
		}

		return new JsonObject {
			["protocolVersion"] = version,
			["capabilities"] = capabilities,
			["serverInfo"] = new JsonObject { ["name"] = ServerName, ["version"] = GetVersion() },
			["instructions"] = "Controls the MesenCE emulator. Typical flow: load_rom, run_frames, screenshot / read_memory. " +
				"The emulator is paused between calls; use run_frames to advance emulation deterministically. " +
				"Documentation (Lua API, debugger expressions, per-console memory maps, recipes): read_doc README.md, or search_docs."
		};
	}

	/// <summary>Supplies the emulator version for serverInfo (set by the hosts; keeps this class free of core/interop dependencies so it can be unit tested).</summary>
	public static Func<string> VersionProvider { get; set; } = () => "unknown";

	private static string GetVersion()
	{
		try {
			return VersionProvider();
		} catch {
			return "unknown";
		}
	}

	private JsonNode ListTools()
	{
		JsonArray tools = new();
		foreach(McpTool tool in _toolOrder) {
			if(ToolFilter != null && !ToolFilter(tool.Name)) {
				continue;
			}
			JsonObject entry = new() {
				["name"] = tool.Name,
				["description"] = tool.Description,
				["inputSchema"] = tool.InputSchema.DeepClone()
			};
			if(tool.Annotations != null) {
				entry["annotations"] = tool.Annotations.DeepClone();
			}
			tools.Append(entry);
		}
		return new JsonObject { ["tools"] = tools };
	}

	private JsonNode ListResources()
	{
		JsonArray list = new();
		foreach(McpResource resource in _resourceOrder) {
			list.Append(new JsonObject {
				["uri"] = resource.Uri,
				["name"] = resource.Name,
				["description"] = resource.Description,
				["mimeType"] = resource.MimeType
			});
		}
		return new JsonObject { ["resources"] = list };
	}

	private JsonNode ReadResource(JsonObject parameters)
	{
		string? uri = null;
		try {
			uri = parameters["uri"]?.GetValue<string>();
		} catch(InvalidOperationException) { }

		if(uri == null || !_resources.TryGetValue(uri, out McpResource? resource)) {
			throw new McpProtocolException(-32002, "Resource not found: " + uri);
		}

		string text;
		lock(_callLock) {
			try {
				text = resource.Reader();
			} catch(McpToolException ex) {
				throw new McpProtocolException(-32603, ex.Message);
			} finally {
				LastCallTick = Environment.TickCount64;
			}
		}

		JsonArray contents = new();
		contents.Append(new JsonObject { ["uri"] = resource.Uri, ["mimeType"] = resource.MimeType, ["text"] = text });
		return new JsonObject { ["contents"] = contents };
	}

	private JsonNode ListPrompts()
	{
		JsonArray list = new();
		foreach(McpPrompt prompt in _promptOrder) {
			JsonArray arguments = new();
			foreach(McpPromptArgument arg in prompt.Arguments) {
				arguments.Append(new JsonObject { ["name"] = arg.Name, ["description"] = arg.Description, ["required"] = arg.Required });
			}
			list.Append(new JsonObject { ["name"] = prompt.Name, ["description"] = prompt.Description, ["arguments"] = arguments });
		}
		return new JsonObject { ["prompts"] = list };
	}

	private JsonNode GetPrompt(JsonObject parameters)
	{
		string? name = null;
		try {
			name = parameters["name"]?.GetValue<string>();
		} catch(InvalidOperationException) { }

		if(name == null || !_prompts.TryGetValue(name, out McpPrompt? prompt)) {
			throw new McpProtocolException(-32602, "Unknown prompt: " + name);
		}

		//Prompt arguments are strings
		Dictionary<string, string> values = new();
		if(parameters["arguments"] is JsonObject given) {
			foreach(KeyValuePair<string, JsonNode?> pair in given) {
				values[pair.Key] = pair.Value?.ToString() ?? "";
			}
		}
		foreach(McpPromptArgument arg in prompt.Arguments) {
			if(arg.Required && (!values.TryGetValue(arg.Name, out string? v) || v.Length == 0)) {
				throw new McpProtocolException(-32602, $"Missing required argument '{arg.Name}' for prompt '{name}'.");
			}
		}

		JsonArray messages = new();
		messages.Append(new JsonObject {
			["role"] = "user",
			["content"] = new JsonObject { ["type"] = "text", ["text"] = prompt.Builder(values) }
		});
		return new JsonObject { ["description"] = prompt.Description, ["messages"] = messages };
	}

	/// <summary>True for a JSON-RPC message without an id (a notification); unparsable text is not.</summary>
	public static bool IsNotification(string body)
	{
		try {
			return JsonNode.Parse(body) is JsonObject o && !o.ContainsKey("id") && o.ContainsKey("method");
		} catch(JsonException) {
			return false;
		}
	}

	private static string? IdKey(JsonNode? id) => id?.ToJsonString();

	private static void HandleCancelled(JsonObject? parameters)
	{
		string? key = IdKey(parameters?["requestId"]);
		if(key == null) {
			return;
		}
		lock(_cancelSync) {
			if(key == _currentCallId) {
				_cancelRequested = true;
			} else {
				//The call may still be waiting for the lock: remember it so that it is skipped (bounded: ids of finished calls pile up)
				if(_cancelledIds.Count >= 64) {
					_cancelledIds.Clear();
				}
				_cancelledIds.Add(key);
			}
		}
	}

	// ---- progress (notifications/progress) -------------------------------------------------------------------
	//Valid while a tool call that carried _meta.progressToken runs.
	private static JsonNode? _progressToken;
	private static Action<string>? _progressNotify;
	private static volatile bool _progressSuspended; //batch reports its own progress, not that of the calls inside it
	private static long _lastProgressTick;
	private static double _lastProgress = -1;

	/// <summary>Minimum time between two progress notifications of one call.</summary>
	public const int ProgressIntervalMs = 500;

	/// <summary>
	/// Tells the client how far the running tool call is (only when it asked for progress with a progressToken and the transport
	/// can deliver it). Rate limited; 'progress' must grow between calls. Safe to call from the tool's thread at any time.
	/// </summary>
	public static void ReportProgress(double progress, double? total = null, string? message = null)
	{
		JsonNode? token = _progressToken;
		Action<string>? notify = _progressNotify;
		long now = Environment.TickCount64;
		if(token == null || notify == null || _progressSuspended || progress <= _lastProgress || now - _lastProgressTick < ProgressIntervalMs) {
			return;
		}
		_lastProgressTick = now;
		_lastProgress = progress;

		JsonObject p = new() { ["progressToken"] = token.DeepClone(), ["progress"] = progress };
		if(total != null) {
			p["total"] = total.Value;
		}
		if(message != null) {
			p["message"] = message;
		}
		try {
			notify(new JsonObject { ["jsonrpc"] = "2.0", ["method"] = "notifications/progress", ["params"] = p }.ToJsonString());
		} catch(Exception) {
			//A client that went away must not break the tool
		}
	}

	private JsonNode CallTool(JsonObject parameters, JsonNode? requestId, Action<string>? notify = null)
	{
		string? name = null;
		try {
			name = parameters["name"]?.GetValue<string>();
		} catch(InvalidOperationException) { }

		if(name == null || !_tools.TryGetValue(name, out McpTool? tool) || (ToolFilter != null && !ToolFilter(name))) {
			throw new McpProtocolException(-32602, "Unknown tool: " + name);
		}

		JsonObject arguments = parameters["arguments"] as JsonObject ?? new JsonObject();

		McpToolResult toolResult;
		string? idKey = IdKey(requestId);
		lock(_callLock) {
			bool skip;
			lock(_cancelSync) {
				skip = idKey != null && _cancelledIds.Remove(idKey);
				_cancelRequested = false;
				_currentCallId = skip ? null : idKey;
			}
			_progressToken = parameters["_meta"]?["progressToken"]?.DeepClone();
			_progressNotify = notify;
			_lastProgressTick = Environment.TickCount64; //the first notification comes after one interval
			_lastProgress = -1;
			_progressSuspended = false;
			try {
				toolResult = skip ? McpToolResult.Error("Cancelled by the client before it started.") : Invoke(tool, arguments);
			} finally {
				_progressToken = null;
				_progressNotify = null;
				lock(_cancelSync) {
					_currentCallId = null;
					_cancelRequested = false;
				}
				LastCallTick = Environment.TickCount64;
			}
		}

		JsonObject reply = new() {
			["content"] = toolResult.Content,
			["isError"] = toolResult.IsError
		};
		if(toolResult.Structured != null && !toolResult.IsError) {
			reply["structuredContent"] = toolResult.Structured;
		}
		return reply;
	}

	// ---- batch ---------------------------------------------------------------------------------------------

	public const int MaxBatchCalls = 50;

	/// <summary>
	/// Registers "batch": several tool calls in one round trip, run in order under one call lock. Every inner call goes through
	/// the same ToolFilter as a direct call, so a tool hidden from the client can't be reached through batch.
	/// </summary>
	public void RegisterBatchTool()
	{
		Register(new McpTool {
			Name = "batch",
			Description = "Runs several tool calls in order in one request and returns all results (text and images), each headed by \"[i] tool: ok|error\". "
				+ "Saves round trips, e.g. [set_input, run_frames, screenshot, read_memory]. Stops at the first error unless stop_on_error is false. At most " + MaxBatchCalls + " calls; batch cannot be nested.",
			InputSchema = McpArgs.Schema(
				new McpParam("calls", "array", "Calls to run: [{tool, arguments?}, ...].", true, McpArgs.Schema(
					new McpParam("tool", "string", "Tool name.", true),
					new McpParam("arguments", "object", "Arguments of that tool."))),
				new McpParam("stop_on_error", "boolean", "Skip the remaining calls after one fails (default true).")),
			Annotations = McpToolHints.For("batch"),
			Handler = RunBatch
		});
	}

	private McpToolResult RunBatch(JsonObject args)
	{
		List<JsonObject> calls = args.GetObjectList("calls");
		bool stopOnError = args.GetBool("stop_on_error", true);
		if(calls.Count == 0 || calls.Count > MaxBatchCalls) {
			throw new McpToolException($"'calls' must have between 1 and {MaxBatchCalls} entries.");
		}

		McpToolResult combined = new();
		bool anyError = false, stopped = false;
		for(int i = 0; i < calls.Count; i++) {
			string name = calls[i]["tool"] is JsonValue v && v.TryGetValue(out string? s) ? s ?? "" : "";
			string header;
			McpToolResult? result = null;
			if(stopped) {
				header = $"[{i}] {name}: skipped";
			} else if(CancelRequested) {
				header = $"[{i}] {name}: cancelled";
				anyError = stopped = true;
			} else if(name == "batch") {
				header = $"[{i}] batch: error";
				result = McpToolResult.Error("batch cannot be nested.");
			} else if(!_tools.TryGetValue(name, out McpTool? tool) || (ToolFilter != null && !ToolFilter(name))) {
				header = $"[{i}] {name}: error";
				result = McpToolResult.Error("Unknown tool: " + name);
			} else {
				ReportProgress(i, calls.Count, $"call {i + 1} of {calls.Count}: {name}");
				_progressSuspended = true;
				try {
					result = Invoke(tool, calls[i]["arguments"] as JsonObject ?? new JsonObject());
				} finally {
					_progressSuspended = false;
				}
				header = $"[{i}] {name}: " + (result.IsError ? "error" : "ok");
			}

			if(result?.IsError == true) {
				anyError = true;
				stopped |= stopOnError;
			}
			combined.Content.Append(new JsonObject { ["type"] = "text", ["text"] = header });
			if(result != null) {
				foreach(JsonNode? item in result.Content) {
					if(item != null) {
						combined.Content.Append(item.DeepClone());
					}
				}
			}
		}
		return anyError ? combined.AsError() : combined;
	}

	/// <summary>Runs a tool handler; expected and unexpected exceptions become an error result.</summary>
	private static McpToolResult Invoke(McpTool tool, JsonObject arguments)
	{
		try {
			return tool.Handler(arguments);
		} catch(McpToolException ex) {
			return McpToolResult.Error(ex.Message);
		} catch(Exception ex) {
			return McpToolResult.Error(ex.GetType().Name + ": " + ex.Message);
		}
	}

	private static string Response(JsonNode? id, JsonNode result)
	{
		return new JsonObject { ["jsonrpc"] = "2.0", ["id"] = id, ["result"] = result }.ToJsonString();
	}

	private static string ErrorResponse(JsonNode? id, int code, string message)
	{
		return new JsonObject {
			["jsonrpc"] = "2.0",
			["id"] = id,
			["error"] = new JsonObject { ["code"] = code, ["message"] = message }
		}.ToJsonString();
	}
}

public sealed class McpProtocolException : Exception
{
	public int Code { get; }
	public McpProtocolException(int code, string message) : base(message) { Code = code; }
}

/// <summary>Thrown by tools for expected failures (bad arguments, no ROM loaded...). Reported to the agent as isError.</summary>
public sealed class McpToolException : Exception
{
	public McpToolException(string message) : base(message) { }
}

/// <summary>A document exposed through resources/list and resources/read.</summary>
public sealed class McpResource
{
	public required string Uri { get; init; }
	public required string Name { get; init; }
	public required string Description { get; init; }
	public string MimeType { get; init; } = "text/plain";
	/// <summary>Produces the content on every read (runs under the tool call lock).</summary>
	public required Func<string> Reader { get; init; }
}

public sealed record McpPromptArgument(string Name, string Description, bool Required = false);

/// <summary>A prompt template exposed through prompts/list and prompts/get.</summary>
public sealed class McpPrompt
{
	public required string Name { get; init; }
	public required string Description { get; init; }
	public IReadOnlyList<McpPromptArgument> Arguments { get; init; } = Array.Empty<McpPromptArgument>();
	public required Func<IReadOnlyDictionary<string, string>, string> Builder { get; init; }
}

public sealed class McpTool
{
	public required string Name { get; init; }
	public required string Description { get; init; }
	public required JsonObject InputSchema { get; init; }
	public required Func<JsonObject, McpToolResult> Handler { get; init; }

	/// <summary>Optional MCP tool annotations (readOnlyHint, destructiveHint...), returned by tools/list.</summary>
	public JsonObject? Annotations { get; init; }
}

public sealed class McpToolResult
{
	public JsonArray Content { get; } = new();
	public bool IsError { get; private init; }

	public static McpToolResult Text(string text)
	{
		McpToolResult result = new();
		result.Content.Append(new JsonObject { ["type"] = "text", ["text"] = text });
		return result;
	}

	public static McpToolResult Error(string message)
	{
		McpToolResult result = new() { IsError = true };
		result.Content.Append(new JsonObject { ["type"] = "text", ["text"] = message });
		return result;
	}

	/// <summary>The same JSON as an object (MCP structuredContent); null for text results.</summary>
	public JsonObject? Structured { get; private set; }

	public static McpToolResult Json(JsonNode node)
	{
		McpToolResult result = Text(node.ToJsonString());
		if(node is JsonObject obj) {
			result.Structured = (JsonObject)obj.DeepClone();
		}
		return result;
	}

	/// <summary>The same content flagged as an error (batch with a failed call).</summary>
	public McpToolResult AsError()
	{
		McpToolResult result = new() { IsError = true };
		foreach(JsonNode? item in Content) {
			if(item != null) {
				result.Content.Append(item.DeepClone());
			}
		}
		return result;
	}

	public McpToolResult WithImage(byte[] png)
	{
		Content.Append(new JsonObject { ["type"] = "image", ["data"] = Convert.ToBase64String(png), ["mimeType"] = "image/png" });
		return this;
	}
}


