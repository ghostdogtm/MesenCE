using System;
using System.Collections.Concurrent;
using System.IO;
using System.Text;
using System.Threading;

namespace Mesen.Mcp;

/// <summary>
/// MCP stdio transport: one JSON-RPC message per line on stdin, responses one per line on stdout.
/// Nothing else may ever be written to stdout; diagnostics go to stderr.
/// </summary>
public sealed class McpStdioTransport
{
	private readonly McpServer _server;

	public McpStdioTransport(McpServer server)
	{
		_server = server;
	}

	/// <summary>Blocks until stdin is closed.</summary>
	public void Run()
	{
		using Stream stdin = Console.OpenStandardInput();
		using Stream stdout = Console.OpenStandardOutput();
		using StreamReader reader = new(stdin, new UTF8Encoding(false));
		using StreamWriter writer = new(stdout, new UTF8Encoding(false)) { AutoFlush = true, NewLine = "\n" };

		//Requests run one after another on a worker thread, while this thread keeps reading: a notification
		//(notifications/cancelled) arriving during a long tool call is handled at once and can stop that call.
		BlockingCollection<string> requests = new();
		object writeLock = new();
		Thread worker = new(() => {
			foreach(string request in requests.GetConsumingEnumerable()) {
				string? response = _server.HandleMessage(request, notification => {
					lock(writeLock) {
						writer.WriteLine(notification);
					}
				});
				if(response != null) {
					lock(writeLock) {
						writer.WriteLine(response);
					}
				}
			}
		}) { IsBackground = true, Name = "MCP stdio worker" };
		worker.Start();

		string? line;
		while((line = reader.ReadLine()) != null) {
			if(string.IsNullOrWhiteSpace(line)) {
				continue;
			}

			if(McpServer.IsNotification(line)) {
				_server.HandleMessage(line);
			} else {
				requests.Add(line);
			}
		}

		requests.CompleteAdding();
		worker.Join();
	}
}
