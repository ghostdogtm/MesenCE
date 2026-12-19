using System;
using System.IO;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Mesen.Mcp;

/// <summary>
/// MCP "Streamable HTTP" transport (POST-only, single JSON response per request, no SSE stream).
/// Listens on loopback only. Optionally requires "Authorization: Bearer &lt;token&gt;".
/// </summary>
public sealed class McpHttpTransport : IDisposable
{
	/// <summary>Largest accepted request body (JSON-RPC messages are small; write_memory hex is the biggest).</summary>
	public const int MaxBodySize = 16 * 1024 * 1024;

	private readonly McpServer _server;
	private HttpListener _listener = new();
	private readonly byte[]? _expectedAuth;
	private readonly int _port;

	public McpHttpTransport(McpServer server, int port, string? token = null)
	{
		_server = server;
		_port = port;
		_expectedAuth = string.IsNullOrEmpty(token) ? null : Encoding.UTF8.GetBytes("Bearer " + token);
		_listener.Prefixes.Add($"http://127.0.0.1:{port}/");
	}

	/// <summary>Whether the IPv6 loopback address ([::1]) is served too (clients that resolve "localhost" to ::1 need it).</summary>
	public bool ListensOnIpv6 { get; private set; }

	public string Url => $"http://127.0.0.1:{_port}/mcp";

	public void Start()
	{
		//Also listen on [::1] when the machine allows it; fall back to IPv4 only otherwise
		_listener.Prefixes.Add($"http://[::1]:{_port}/");
		try {
			_listener.Start();
			ListensOnIpv6 = true;
		} catch(Exception) {
			try { _listener.Close(); } catch { }
			_listener = new HttpListener();
			_listener.Prefixes.Add($"http://127.0.0.1:{_port}/");
			_listener.Start();
		}
		Task.Run(AcceptLoop);
	}

	public void Dispose()
	{
		try {
			_listener.Close();
		} catch { }
	}

	private async Task AcceptLoop()
	{
		while(_listener.IsListening) {
			HttpListenerContext context;
			try {
				context = await _listener.GetContextAsync();
			} catch {
				break;
			}
			_ = Task.Run(() => HandleRequest(context));
		}
	}

	private void HandleRequest(HttpListenerContext context)
	{
		HttpListenerResponse response = context.Response;
		try {
			HttpListenerRequest request = context.Request;

			string path = request.Url?.AbsolutePath.TrimEnd('/') ?? "";
			if(path != "/mcp" && path != "") {
				Respond(response, 404, "Not found");
				return;
			}

			//Protect against DNS-rebinding: browsers always send Origin for cross-site requests
			string? origin = request.Headers["Origin"];
			if(origin != null && !IsLocalOrigin(origin)) {
				Respond(response, 403, "Forbidden origin");
				return;
			}

			if(_expectedAuth != null && !IsAuthorized(request.Headers["Authorization"])) {
				response.AddHeader("WWW-Authenticate", "Bearer");
				Respond(response, 401, "Unauthorized");
				return;
			}

			if(request.HttpMethod != "POST") {
				response.AddHeader("Allow", "POST");
				Respond(response, 405, "Only POST is supported");
				return;
			}

			string? body = request.ContentLength64 > MaxBodySize ? null : ReadBody(request.InputStream);
			if(body == null) {
				Respond(response, 413, "Request body too large");
				return;
			}

			//Progress notifications need a stream: only for clients that accept SSE, and the stream starts at the first notification
			bool acceptsSse = (request.Headers["Accept"] ?? "").Contains("text/event-stream", StringComparison.OrdinalIgnoreCase);
			bool streaming = false, broken = false;
			Action<string>? notify = acceptsSse ? line => {
				if(broken) {
					return;
				}
				try {
					if(!streaming) {
						response.StatusCode = 200;
						response.ContentType = "text/event-stream; charset=utf-8";
						response.SendChunked = true;
						response.AddHeader("Cache-Control", "no-cache");
						streaming = true;
					}
					WriteEvent(response, line);
				} catch {
					broken = true; //client disconnected
				}
			} : null;

			string? result = _server.HandleMessage(body, notify);
			if(streaming) {
				if(result != null && !broken) {
					WriteEvent(response, result);
				}
				response.Close();
			} else if(result == null) {
				Respond(response, 202, null);
			} else {
				Respond(response, 200, result, "application/json");
			}
		} catch {
			try {
				Respond(response, 500, "Internal error");
			} catch { }
		}
	}

	private bool IsAuthorized(string? header)
	{
		//Constant-time comparison, so the token cannot be guessed byte by byte from response timings
		byte[] actual = Encoding.UTF8.GetBytes(header ?? "");
		return CryptographicOperations.FixedTimeEquals(actual, _expectedAuth);
	}

	/// <summary>Reads the body as UTF-8, or returns null when it is larger than MaxBodySize (also for chunked requests without Content-Length).</summary>
	private static string? ReadBody(Stream input)
	{
		using MemoryStream buffer = new();
		byte[] chunk = new byte[65536];
		int read;
		while((read = input.Read(chunk, 0, chunk.Length)) > 0) {
			if(buffer.Length + read > MaxBodySize) {
				return null;
			}
			buffer.Write(chunk, 0, read);
		}
		return Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
	}

	private static bool IsLocalOrigin(string origin)
	{
		if(!Uri.TryCreate(origin, UriKind.Absolute, out Uri? uri)) {
			return false;
		}
		return uri.Host == "localhost" || uri.Host == "127.0.0.1" || uri.Host == "[::1]" || uri.Host == "::1";
	}

	private static void WriteEvent(HttpListenerResponse response, string json)
	{
		byte[] data = Encoding.UTF8.GetBytes("event: message\ndata: " + json + "\n\n");
		response.OutputStream.Write(data, 0, data.Length);
		response.OutputStream.Flush();
	}

	private static void Respond(HttpListenerResponse response, int status, string? body, string contentType = "text/plain")
	{
		response.StatusCode = status;
		if(body != null) {
			byte[] data = Encoding.UTF8.GetBytes(body);
			response.ContentType = contentType + "; charset=utf-8";
			response.ContentLength64 = data.Length;
			response.OutputStream.Write(data, 0, data.Length);
		} else {
			response.ContentLength64 = 0;
		}
		response.Close();
	}
}
