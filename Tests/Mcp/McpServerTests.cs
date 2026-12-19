using System;
using System.Linq;
using System.Text.Json.Nodes;
using Mesen.Mcp;
using Xunit;

namespace Mesen.Mcp.Tests;

public class McpServerTests
{
	private static McpServer CreateServer()
	{
		McpServer server = new();
		server.Register(new McpTool {
			Name = "echo",
			Description = "Echoes the text argument",
			InputSchema = McpArgs.Schema(new McpParam("text", "string", "Text", true)),
			Handler = args => McpToolResult.Text(args.GetString("text"))
		});
		server.Register(new McpTool {
			Name = "fail",
			Description = "Throws an expected tool error",
			InputSchema = McpArgs.Schema(),
			Handler = _ => throw new McpToolException("expected failure")
		});
		server.Register(new McpTool {
			Name = "crash",
			Description = "Throws an unexpected exception",
			InputSchema = McpArgs.Schema(),
			Handler = _ => throw new InvalidOperationException("boom")
		});
		server.Register(new McpTool {
			Name = "control_only",
			Description = "Hidden when control is disallowed",
			InputSchema = McpArgs.Schema(),
			Handler = _ => McpToolResult.Text("ok")
		});
		return server;
	}

	private static JsonObject Send(McpServer server, string json)
	{
		string? response = server.HandleMessage(json);
		Assert.NotNull(response);
		return (JsonObject)JsonNode.Parse(response!)!;
	}

	private static JsonObject Call(McpServer server, string tool, string argumentsJson = "{}")
	{
		return Send(server, "{\"jsonrpc\":\"2.0\",\"id\":7,\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":" + argumentsJson + "}}");
	}

	[Fact]
	public void Initialize_EchoesSupportedProtocolVersion()
	{
		JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"2024-11-05"}}""");
		Assert.Equal("2024-11-05", (string?)r["result"]!["protocolVersion"]);
		Assert.Equal(McpServer.ServerName, (string?)r["result"]!["serverInfo"]!["name"]);
		Assert.NotNull(r["result"]!["capabilities"]!["tools"]);
	}

	[Fact]
	public void Initialize_UnknownVersionFallsBackToLatest()
	{
		JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{"protocolVersion":"1999-01-01"}}""");
		Assert.Equal("2025-11-25", (string?)r["result"]!["protocolVersion"]);
	}

	[Fact]
	public void Initialize_UsesVersionProvider()
	{
		Func<string> original = McpServer.VersionProvider;
		try {
			McpServer.VersionProvider = () => "9.9.9";
			JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""");
			Assert.Equal("9.9.9", (string?)r["result"]!["serverInfo"]!["version"]);
		} finally {
			McpServer.VersionProvider = original;
		}
	}

	[Fact]
	public void Notification_ProducesNoResponse()
	{
		Assert.Null(CreateServer().HandleMessage("""{"jsonrpc":"2.0","method":"notifications/initialized"}"""));
	}

	[Fact]
	public void Ping_ReturnsEmptyResult()
	{
		JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":"abc","method":"ping"}""");
		Assert.Equal("abc", (string?)r["id"]);
		Assert.Empty((JsonObject)r["result"]!);
	}

	[Fact]
	public void InvalidJson_ReturnsParseError()
	{
		JsonObject r = Send(CreateServer(), "{not json");
		Assert.Equal(-32700, (int)r["error"]!["code"]!);
	}

	[Fact]
	public void NonObjectRequest_ReturnsInvalidRequest()
	{
		JsonObject r = Send(CreateServer(), "[1,2,3]");
		Assert.Equal(-32600, (int)r["error"]!["code"]!);
	}

	[Fact]
	public void MissingMethod_ReturnsInvalidRequest()
	{
		JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":1}""");
		Assert.Equal(-32600, (int)r["error"]!["code"]!);
	}

	[Fact]
	public void UnknownMethod_ReturnsMethodNotFound()
	{
		JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":1,"method":"sampling/createMessage"}""");
		Assert.Equal(-32601, (int)r["error"]!["code"]!);
	}

	[Fact]
	public void ToolsList_ReturnsRegisteredToolsWithSchemas()
	{
		JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""");
		JsonArray tools = (JsonArray)r["result"]!["tools"]!;
		Assert.Equal(4, tools.Count);
		JsonNode echo = tools[0]!;
		Assert.Equal("echo", (string?)echo["name"]);
		Assert.Equal("object", (string?)echo["inputSchema"]!["type"]);
		Assert.Equal("text", (string?)echo["inputSchema"]!["required"]![0]);
	}

	[Fact]
	public void ToolsCall_ReturnsToolOutput()
	{
		JsonObject r = Call(CreateServer(), "echo", """{"text":"hello"}""");
		Assert.False((bool)r["result"]!["isError"]!);
		Assert.Equal("hello", (string?)r["result"]!["content"]![0]!["text"]);
	}

	[Fact]
	public void ToolsCall_UnknownTool_IsProtocolError()
	{
		JsonObject r = Call(CreateServer(), "nope");
		Assert.Equal(-32602, (int)r["error"]!["code"]!);
	}

	[Fact]
	public void ToolsCall_ToolException_BecomesIsErrorResult()
	{
		JsonObject r = Call(CreateServer(), "fail");
		Assert.True((bool)r["result"]!["isError"]!);
		Assert.Equal("expected failure", (string?)r["result"]!["content"]![0]!["text"]);
	}

	[Fact]
	public void ToolsCall_UnexpectedException_BecomesIsErrorResult()
	{
		JsonObject r = Call(CreateServer(), "crash");
		Assert.True((bool)r["result"]!["isError"]!);
		Assert.Contains("boom", (string?)r["result"]!["content"]![0]!["text"]);
	}

	[Fact]
	public void ToolsCall_MissingRequiredArgument_BecomesIsErrorResult()
	{
		JsonObject r = Call(CreateServer(), "echo");
		Assert.True((bool)r["result"]!["isError"]!);
		Assert.Contains("text", (string?)r["result"]!["content"]![0]!["text"]);
	}

	[Fact]
	public void ToolFilter_HidesAndBlocksTools()
	{
		McpServer server = CreateServer();
		server.ToolFilter = name => name != "control_only";

		JsonArray tools = (JsonArray)Send(server, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")["result"]!["tools"]!;
		Assert.Equal(3, tools.Count);
		Assert.DoesNotContain(tools, t => (string?)t!["name"] == "control_only");

		JsonObject r = Call(server, "control_only");
		Assert.Equal(-32602, (int)r["error"]!["code"]!);
	}

	[Fact]
	public void ToolsCall_ImageResultIncludesBase64Png()
	{
		McpServer server = new();
		server.Register(new McpTool {
			Name = "img", Description = "", InputSchema = McpArgs.Schema(),
			Handler = _ => McpToolResult.Text("caption").WithImage(new byte[] { 1, 2, 3 })
		});
		JsonObject r = Call(server, "img");
		JsonNode image = r["result"]!["content"]![1]!;
		Assert.Equal("image", (string?)image["type"]);
		Assert.Equal("image/png", (string?)image["mimeType"]);
		Assert.Equal(Convert.ToBase64String(new byte[] { 1, 2, 3 }), (string?)image["data"]);
	}

	[Fact]
	public void Register_SameNameTwice_ListsOnceAndUsesLatest()
	{
		McpServer server = new();
		server.Register(new McpTool { Name = "dup", Description = "first", InputSchema = McpArgs.Schema(), Handler = _ => McpToolResult.Text("first") });
		server.Register(new McpTool { Name = "other", Description = "", InputSchema = McpArgs.Schema(), Handler = _ => McpToolResult.Text("other") });
		server.Register(new McpTool { Name = "dup", Description = "second", InputSchema = McpArgs.Schema(), Handler = _ => McpToolResult.Text("second") });

		JsonArray tools = (JsonArray)Send(server, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")["result"]!["tools"]!;
		Assert.Equal(2, tools.Count);
		Assert.Equal("dup", (string?)tools[0]!["name"]);
		Assert.Equal("second", (string?)tools[0]!["description"]);
		Assert.Equal("second", (string?)Call(server, "dup")["result"]!["content"]![0]!["text"]);
	}

	[Fact]
	public async System.Threading.Tasks.Task ToolCalls_AreSerializedAcrossServerInstances()
	{
		//The GUI host replaces its server on settings changes: a call on the old server must not overlap with the new one
		using System.Threading.ManualResetEventSlim entered = new(false);
		using System.Threading.ManualResetEventSlim release = new(false);
		bool secondRan = false;

		McpServer first = new();
		first.Register(new McpTool { Name = "slow", Description = "", InputSchema = McpArgs.Schema(), Handler = _ => {
			entered.Set();
			release.Wait(5000);
			return McpToolResult.Text("slow");
		} });
		McpServer second = new();
		second.Register(new McpTool { Name = "fast", Description = "", InputSchema = McpArgs.Schema(), Handler = _ => {
			secondRan = true;
			return McpToolResult.Text("fast");
		} });

		Assert.Same(first.CallLock, second.CallLock);

		System.Threading.Tasks.Task slow = System.Threading.Tasks.Task.Run(() => Call(first, "slow"));
		Assert.True(entered.Wait(5000));
		System.Threading.Tasks.Task fast = System.Threading.Tasks.Task.Run(() => Call(second, "fast"));
		Assert.NotSame(fast, await System.Threading.Tasks.Task.WhenAny(fast, System.Threading.Tasks.Task.Delay(300)));
		Assert.False(secondRan);

		release.Set();
		await System.Threading.Tasks.Task.WhenAll(slow, fast).WaitAsync(TimeSpan.FromSeconds(5));
		Assert.True(secondRan);
	}

	private static McpServer CreateServerWithContent()
	{
		McpServer server = CreateServer();
		int reads = 0;
		server.RegisterResource(new McpResource {
			Uri = "test://guide", Name = "guide", Description = "A guide", MimeType = "text/markdown",
			Reader = () => "hello " + (++reads)
		});
		server.RegisterResource(new McpResource {
			Uri = "test://broken", Name = "broken", Description = "Fails", Reader = () => throw new McpToolException("no rom")
		});
		server.RegisterPrompt(new McpPrompt {
			Name = "greet", Description = "Greets",
			Arguments = new[] { new McpPromptArgument("who", "Who to greet", true), new McpPromptArgument("how", "How") },
			Builder = a => "Hello " + a["who"] + (a.TryGetValue("how", out string? how) ? " " + how : "")
		});
		return server;
	}

	[Fact]
	public void Initialize_AdvertisesResourcesAndPromptsOnlyWhenRegistered()
	{
		const string init = """{"jsonrpc":"2.0","id":1,"method":"initialize","params":{}}""";
		JsonObject bare = Send(CreateServer(), init);
		Assert.Null(bare["result"]!["capabilities"]!["resources"]);
		Assert.Null(bare["result"]!["capabilities"]!["prompts"]);

		JsonObject full = Send(CreateServerWithContent(), init);
		Assert.NotNull(full["result"]!["capabilities"]!["resources"]);
		Assert.NotNull(full["result"]!["capabilities"]!["prompts"]);
	}

	[Fact]
	public void ResourcesList_DescribesTheRegisteredResources()
	{
		JsonObject r = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"resources/list"}""");
		JsonArray list = r["result"]!["resources"]!.AsArray();
		Assert.Equal(2, list.Count);
		Assert.Equal("test://guide", (string?)list[0]!["uri"]);
		Assert.Equal("text/markdown", (string?)list[0]!["mimeType"]);
		Assert.Equal("text/plain", (string?)list[1]!["mimeType"]);
	}

	[Fact]
	public void ResourcesRead_ReturnsFreshContentEveryTime()
	{
		McpServer server = CreateServerWithContent();
		const string req = """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"test://guide"}}""";
		Assert.Equal("hello 1", (string?)Send(server, req)["result"]!["contents"]![0]!["text"]);
		JsonObject second = Send(server, req);
		Assert.Equal("hello 2", (string?)second["result"]!["contents"]![0]!["text"]);
		Assert.Equal("test://guide", (string?)second["result"]!["contents"]![0]!["uri"]);
	}

	[Fact]
	public void ResourcesRead_UnknownUriIsAnError()
	{
		JsonObject r = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"test://nope"}}""");
		Assert.Equal(-32002, (int?)r["error"]!["code"]);
		JsonObject missing = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{}}""");
		Assert.Equal(-32002, (int?)missing["error"]!["code"]);
	}

	[Fact]
	public void ResourcesRead_ReaderFailureBecomesAnErrorResponse()
	{
		JsonObject r = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"test://broken"}}""");
		Assert.Equal("no rom", (string?)r["error"]!["message"]);
	}

	[Fact]
	public void ResourceTemplatesList_IsEmpty()
	{
		JsonObject r = Send(CreateServer(), """{"jsonrpc":"2.0","id":1,"method":"resources/templates/list"}""");
		Assert.Empty(r["result"]!["resourceTemplates"]!.AsArray());
	}

	[Fact]
	public void PromptsList_DescribesArguments()
	{
		JsonObject r = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"prompts/list"}""");
		JsonObject prompt = r["result"]!["prompts"]![0]!.AsObject();
		Assert.Equal("greet", (string?)prompt["name"]);
		Assert.Equal(2, prompt["arguments"]!.AsArray().Count);
		Assert.True((bool?)prompt["arguments"]![0]!["required"]);
		Assert.False((bool?)prompt["arguments"]![1]!["required"]);
	}

	[Fact]
	public void PromptsGet_FillsInTheArguments()
	{
		JsonObject r = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"prompts/get","params":{"name":"greet","arguments":{"who":"Mesen","how":"warmly"}}}""");
		JsonObject message = r["result"]!["messages"]![0]!.AsObject();
		Assert.Equal("user", (string?)message["role"]);
		Assert.Equal("text", (string?)message["content"]!["type"]);
		Assert.Equal("Hello Mesen warmly", (string?)message["content"]!["text"]);
	}

	[Fact]
	public void PromptsGet_OptionalArgumentMayBeOmitted()
	{
		JsonObject r = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"prompts/get","params":{"name":"greet","arguments":{"who":"Mesen"}}}""");
		Assert.Equal("Hello Mesen", (string?)r["result"]!["messages"]![0]!["content"]!["text"]);
	}

	[Fact]
	public void PromptsGet_MissingRequiredArgumentAndUnknownPromptAreErrors()
	{
		JsonObject missing = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"prompts/get","params":{"name":"greet"}}""");
		Assert.Equal(-32602, (int?)missing["error"]!["code"]);
		JsonObject unknown = Send(CreateServerWithContent(), """{"jsonrpc":"2.0","id":1,"method":"prompts/get","params":{"name":"nope"}}""");
		Assert.Equal(-32602, (int?)unknown["error"]!["code"]);
	}

	[Fact]
	public void Register_SameResourceOrPromptTwiceReplacesIt()
	{
		McpServer server = CreateServerWithContent();
		server.RegisterResource(new McpResource { Uri = "test://guide", Name = "guide2", Description = "d", Reader = () => "new" });
		server.RegisterPrompt(new McpPrompt { Name = "greet", Description = "d2", Builder = _ => "new" });
		Assert.Equal(2, Send(server, """{"jsonrpc":"2.0","id":1,"method":"resources/list"}""")["result"]!["resources"]!.AsArray().Count);
		Assert.Single(Send(server, """{"jsonrpc":"2.0","id":1,"method":"prompts/list"}""")["result"]!["prompts"]!.AsArray());
		Assert.Equal("new", (string?)Send(server, """{"jsonrpc":"2.0","id":1,"method":"resources/read","params":{"uri":"test://guide"}}""")["result"]!["contents"]![0]!["text"]);
	}

	// ---- cancellation (notifications/cancelled) ------------------------------------------------------------

	private static string CallWithId(int id, string tool) =>
		"{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":{}}}";

	private static string Cancelled(int id) =>
		"{\"jsonrpc\":\"2.0\",\"method\":\"notifications/cancelled\",\"params\":{\"requestId\":" + id + "}}";

	[Fact]
	public void Cancelled_FlagsOnlyTheRunningCall()
	{
		McpServer server = CreateServer();
		bool? beforeOwn = null, afterOwn = null, afterOther = null;
		server.Register(new McpTool {
			Name = "slow", Description = "d", InputSchema = McpArgs.Schema(),
			Handler = _ => {
				beforeOwn = McpServer.CancelRequested;
				Assert.Null(server.HandleMessage(Cancelled(9001))); //another request: ignored while this one runs
				afterOther = McpServer.CancelRequested;
				Assert.Null(server.HandleMessage(Cancelled(4201)));
				afterOwn = McpServer.CancelRequested;
				return McpToolResult.Text("done");
			}
		});
		Send(server, CallWithId(4201, "slow"));
		Assert.False(beforeOwn);
		Assert.False(afterOther);
		Assert.True(afterOwn);
		Assert.False(McpServer.CancelRequested); //reset when the call ends
		//The next call starts clean
		bool? next = null;
		server.Register(new McpTool { Name = "peek", Description = "d", InputSchema = McpArgs.Schema(), Handler = _ => { next = McpServer.CancelRequested; return McpToolResult.Text("x"); } });
		Send(server, CallWithId(4202, "peek"));
		Assert.False(next);
	}

	[Fact]
	public void Cancelled_BeforeTheCallStarts_SkipsIt()
	{
		McpServer server = CreateServer();
		int runs = 0;
		server.Register(new McpTool { Name = "count", Description = "d", InputSchema = McpArgs.Schema(), Handler = _ => { runs++; return McpToolResult.Text("x"); } });
		server.HandleMessage(Cancelled(4301)); //arrives while the call still waits for the call lock
		JsonObject r = Send(server, CallWithId(4301, "count"));
		Assert.Equal(0, runs);
		Assert.True((bool?)r["result"]!["isError"]);
		//The id is consumed: a later call with it runs normally
		Send(server, CallWithId(4301, "count"));
		Assert.Equal(1, runs);
	}

	[Fact]
	public void IsNotification_DistinguishesNotificationsFromRequests()
	{
		Assert.True(McpServer.IsNotification(Cancelled(1)));
		Assert.False(McpServer.IsNotification(CallWithId(1, "echo")));
		Assert.False(McpServer.IsNotification("not json"));
	}

	// ---- annotations, structuredContent, batch ---------------------------------------------------------------

	[Fact]
	public void ToolsList_ReturnsAnnotationsWhenSet()
	{
		McpServer server = CreateServer();
		server.Register(new McpTool { Name = "peek", Description = "d", InputSchema = McpArgs.Schema(), Handler = _ => McpToolResult.Text("x"), Annotations = McpToolHints.For("read_memory") });
		JsonArray tools = Send(server, """{"jsonrpc":"2.0","id":1,"method":"tools/list"}""")["result"]!["tools"]!.AsArray();
		JsonObject peek = tools.First(t => (string?)t!["name"] == "peek")!.AsObject();
		Assert.True((bool?)peek["annotations"]!["readOnlyHint"]);
		Assert.False((bool?)peek["annotations"]!["openWorldHint"]);
		Assert.Null(tools.First(t => (string?)t!["name"] == "echo")!["annotations"]); //not set -> not returned
	}

	[Theory]
	[InlineData("get_status", true, null)]
	[InlineData("read_memory", true, null)]
	[InlineData("load_rom", false, true)]
	[InlineData("write_memory", false, true)]
	[InlineData("pause", false, false)]
	[InlineData("unknown_tool", false, false)]
	public void ToolHints_ClassifyTools(string name, bool readOnly, bool? destructive)
	{
		JsonObject hints = McpToolHints.For(name);
		Assert.Equal(readOnly, (bool?)hints["readOnlyHint"]);
		Assert.Equal(destructive, (bool?)hints["destructiveHint"]); //read-only tools carry no destructiveHint
		Assert.Equal(false, (bool?)hints["openWorldHint"]);
	}

	[Fact]
	public void ToolHints_BatchCanDestroy() => Assert.True((bool?)McpToolHints.For("batch")["destructiveHint"]);

	[Fact]
	public void Call_JsonResultAlsoReturnsStructuredContent()
	{
		McpServer server = CreateServer();
		server.Register(new McpTool { Name = "obj", Description = "d", InputSchema = McpArgs.Schema(), Handler = _ => McpToolResult.Json(new JsonObject { ["a"] = 1 }) });
		JsonObject result = (JsonObject)Call(server, "obj")["result"]!;
		Assert.Equal(1, (int?)result["structuredContent"]!["a"]);
		Assert.Equal("{\"a\":1}", (string?)result["content"]![0]!["text"]);
		Assert.Null(((JsonObject)Call(server, "echo", """{"text":"hi"}""")["result"]!)["structuredContent"]);
	}

	private static McpServer CreateBatchServer()
	{
		McpServer server = CreateServer();
		server.RegisterBatchTool();
		return server;
	}

	private static JsonObject Batch(McpServer server, string argumentsJson) => Call(server, "batch", argumentsJson);

	private static string[] Texts(JsonObject response) =>
		response["result"]!["content"]!.AsArray().Select(c => (string?)c!["text"] ?? "").ToArray();

	[Fact]
	public void Batch_RunsCallsInOrderAndHeadsEachResult()
	{
		JsonObject r = Batch(CreateBatchServer(), """{"calls":[{"tool":"echo","arguments":{"text":"one"}},{"tool":"echo","arguments":{"text":"two"}}]}""");
		Assert.False((bool?)r["result"]!["isError"]);
		Assert.Equal(new[] { "[0] echo: ok", "one", "[1] echo: ok", "two" }, Texts(r));
	}

	[Fact]
	public void Batch_StopsAtTheFirstErrorByDefault()
	{
		JsonObject r = Batch(CreateBatchServer(), """{"calls":[{"tool":"echo","arguments":{"text":"a"}},{"tool":"fail"},{"tool":"echo","arguments":{"text":"never"}}]}""");
		Assert.True((bool?)r["result"]!["isError"]);
		Assert.Equal(new[] { "[0] echo: ok", "a", "[1] fail: error", "expected failure", "[2] echo: skipped" }, Texts(r));
	}

	[Fact]
	public void Batch_ContinuesAfterAnErrorWhenAsked()
	{
		JsonObject r = Batch(CreateBatchServer(), """{"stop_on_error":false,"calls":[{"tool":"fail"},{"tool":"echo","arguments":{"text":"still"}},{"tool":"crash"}]}""");
		Assert.True((bool?)r["result"]!["isError"]);
		string[] t = Texts(r);
		Assert.Contains("[1] echo: ok", t);
		Assert.Contains("still", t);
		Assert.Contains("[2] crash: error", t);
		Assert.Contains("InvalidOperationException: boom", t);
	}

	[Fact]
	public void Batch_RejectsNestingUnknownToolsAndBadLists()
	{
		McpServer server = CreateBatchServer();
		Assert.Contains("[0] batch: error", Texts(Batch(server, """{"calls":[{"tool":"batch","arguments":{"calls":[]}}]}""")));
		Assert.Contains("Unknown tool: nope", Texts(Batch(server, """{"calls":[{"tool":"nope"}]}""")));
		Assert.Contains("[0] : error", Texts(Batch(server, """{"calls":[{"arguments":{}}]}""")));
		Assert.True((bool?)Batch(server, """{"calls":[]}""")["result"]!["isError"]);
		string many = string.Join(",", Enumerable.Repeat("""{"tool":"echo","arguments":{"text":"x"}}""", McpServer.MaxBatchCalls + 1));
		Assert.True((bool?)Batch(server, "{\"calls\":[" + many + "]}")["result"]!["isError"]);
	}

	[Fact]
	public void Batch_AppliesTheToolFilterToInnerCalls()
	{
		McpServer server = CreateBatchServer();
		server.ToolFilter = name => name != "control_only";
		JsonObject r = Batch(server, """{"stop_on_error":false,"calls":[{"tool":"control_only"},{"tool":"echo","arguments":{"text":"ok"}}]}""");
		Assert.Contains("[0] control_only: error", Texts(r));
		Assert.Contains("Unknown tool: control_only", Texts(r));
		Assert.Contains("[1] echo: ok", Texts(r));
	}

	[Fact]
	public void Batch_KeepsImagesOfInnerCalls()
	{
		McpServer server = CreateBatchServer();
		server.Register(new McpTool { Name = "pic", Description = "d", InputSchema = McpArgs.Schema(), Handler = _ => McpToolResult.Text("caption").WithImage(new byte[] { 1, 2, 3 }) });
		JsonArray content = Batch(server, """{"calls":[{"tool":"pic"}]}""")["result"]!["content"]!.AsArray();
		Assert.Equal(3, content.Count);
		Assert.Equal("image", (string?)content[2]!["type"]);
		Assert.Equal("AQID", (string?)content[2]!["data"]);
	}

	[Fact]
	public void Batch_StopsWhenTheCallIsCancelled()
	{
		McpServer server = CreateBatchServer();
		server.Register(new McpTool { Name = "cancel_me", Description = "d", InputSchema = McpArgs.Schema(), Handler = _ => { server.HandleMessage(Cancelled(4401)); return McpToolResult.Text("x"); } });
		JsonObject r = Send(server, "{\"jsonrpc\":\"2.0\",\"id\":4401,\"method\":\"tools/call\",\"params\":{\"name\":\"batch\",\"arguments\":{\"calls\":[{\"tool\":\"cancel_me\"},{\"tool\":\"echo\",\"arguments\":{\"text\":\"late\"}}]}}}");
		Assert.Contains("[1] echo: cancelled", Texts(r));
		Assert.True((bool?)r["result"]!["isError"]);
	}

	// ---- protocol versions and progress ----------------------------------------------------------------------

	[Theory]
	[InlineData("2025-11-25")]
	[InlineData("2025-06-18")]
	[InlineData("2025-03-26")]
	public void Initialize_AcceptsEverySupportedVersion(string version)
	{
		JsonObject r = Send(CreateServer(), "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":\"" + version + "\"}}");
		Assert.Equal(version, (string?)r["result"]!["protocolVersion"]);
	}

	private static string CallWithToken(int id, string tool, string tokenJson) =>
		"{\"jsonrpc\":\"2.0\",\"id\":" + id + ",\"method\":\"tools/call\",\"params\":{\"name\":\"" + tool + "\",\"arguments\":{},\"_meta\":{\"progressToken\":" + tokenJson + "}}}";

	private static McpServer CreateProgressServer()
	{
		McpServer server = CreateServer();
		server.Register(new McpTool {
			Name = "work", Description = "d", InputSchema = McpArgs.Schema(),
			Handler = _ => {
				System.Threading.Thread.Sleep(McpServer.ProgressIntervalMs + 100);
				McpServer.ReportProgress(1, 10, "step");
				McpServer.ReportProgress(2, 10, "too soon"); //rate limited
				return McpToolResult.Text("done");
			}
		});
		return server;
	}

	[Fact]
	public void Progress_IsSentWithTheClientsToken_AndRateLimited()
	{
		System.Collections.Generic.List<string> sent = new();
		string? response = CreateProgressServer().HandleMessage(CallWithToken(4501, "work", "\"tok\""), sent.Add);
		Assert.NotNull(response);
		JsonObject n = (JsonObject)JsonNode.Parse(Assert.Single(sent))!;
		Assert.Equal("notifications/progress", (string?)n["method"]);
		Assert.Null(n["id"]);
		Assert.Equal("tok", (string?)n["params"]!["progressToken"]);
		Assert.Equal(1, (double?)n["params"]!["progress"]);
		Assert.Equal(10, (double?)n["params"]!["total"]);
		Assert.Equal("step", (string?)n["params"]!["message"]);
	}

	[Fact]
	public void Progress_KeepsANumericToken()
	{
		System.Collections.Generic.List<string> sent = new();
		CreateProgressServer().HandleMessage(CallWithToken(4502, "work", "77"), sent.Add);
		Assert.Equal(77, (int?)JsonNode.Parse(Assert.Single(sent))!["params"]!["progressToken"]);
	}

	[Fact]
	public void Progress_NotSentWithoutTokenOrWithoutSink()
	{
		McpServer server = CreateProgressServer();
		System.Collections.Generic.List<string> sent = new();
		server.HandleMessage(CallWithId(4503, "work"), sent.Add); //no progressToken
		Assert.Empty(sent);
		Assert.NotNull(server.HandleMessage(CallWithToken(4504, "work", "1"))); //no sink: must not throw
	}

	[Fact]
	public void Progress_StopsWhenTheCallEnds()
	{
		System.Collections.Generic.List<string> sent = new();
		CreateProgressServer().HandleMessage(CallWithToken(4505, "work", "1"), sent.Add);
		sent.Clear();
		System.Threading.Thread.Sleep(McpServer.ProgressIntervalMs + 100);
		McpServer.ReportProgress(50, 100);
		Assert.Empty(sent);
	}
}
