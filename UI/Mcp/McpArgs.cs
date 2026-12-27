using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Mesen.Mcp;

/// <summary>Helpers to build JSON schemas for tool inputs and to read tool arguments safely.</summary>
public static class McpArgs
{
	/// <summary>Non-generic JsonArray.Add (the generic overload is not trimming/AOT friendly).</summary>
	public static void Append(this JsonArray array, JsonNode node)
	{
		array.Add(node);
	}

	public static bool Has(this JsonObject args, string name)
	{
		return args[name] != null;
	}

	public static JsonObject Schema(params McpParam[] parameters)
	{
		JsonObject properties = new();
		JsonArray required = new();
		foreach(McpParam p in parameters) {
			JsonObject prop = new() { ["type"] = p.Type, ["description"] = p.Description };
			if(p.Type == "array") {
				//Arrays hold strings unless the parameter describes its items (an object schema)
				prop["items"] = p.Items != null ? p.Items.DeepClone() : new JsonObject { ["type"] = "string" };
			}
			properties[p.Name] = prop;
			if(p.Required) {
				required.Add((JsonNode)p.Name);
			}
		}

		JsonObject schema = new() { ["type"] = "object", ["properties"] = properties };
		if(required.Count > 0) {
			schema["required"] = required;
		}
		return schema;
	}

	public static string GetString(this JsonObject args, string name, string? defaultValue = null)
	{
		JsonNode? node = args[name];
		if(node == null) {
			return defaultValue ?? throw new McpToolException($"Missing required argument '{name}'.");
		}
		try {
			return node.GetValue<string>();
		} catch(InvalidOperationException) {
			return node.ToString();
		}
	}

	public static bool GetBool(this JsonObject args, string name, bool defaultValue)
	{
		JsonNode? node = args[name];
		if(node == null) {
			return defaultValue;
		}
		try {
			return node.GetValue<bool>();
		} catch(InvalidOperationException) {
			throw new McpToolException($"Argument '{name}' must be a boolean.");
		}
	}

	/// <summary>Optional string argument limited to the given values (case-insensitive): index of the value, null when missing.</summary>
	public static int? GetChoice(this JsonObject args, string name, params string[] choices)
	{
		if(args[name] == null) {
			return null;
		}
		string value = args.GetString(name);
		for(int i = 0; i < choices.Length; i++) {
			if(string.Equals(choices[i], value, StringComparison.OrdinalIgnoreCase)) {
				return i;
			}
		}
		throw new McpToolException($"Argument '{name}' must be one of: {string.Join(", ", choices)}.");
	}

	/// <summary>Optional integer argument limited to a range: null when missing.</summary>
	public static long? GetOptionalInt(this JsonObject args, string name, long min, long max)
	{
		if(args[name] == null) {
			return null;
		}
		long value = args.GetInt(name);
		if(value < min || value > max) {
			throw new McpToolException($"Argument '{name}' must be between {min} and {max}.");
		}
		return value;
	}

	/// <summary>Reads an integer given either as a JSON number or as a string ("123", "0x2000", "$2000").</summary>
	public static long GetInt(this JsonObject args, string name, long? defaultValue = null)
	{
		JsonNode? node = args[name];
		if(node == null) {
			return defaultValue ?? throw new McpToolException($"Missing required argument '{name}'.");
		}

		try {
			return node.GetValue<long>();
		} catch(Exception ex) when(ex is InvalidOperationException || ex is FormatException) { }

		try {
			return ParseNumber(node.GetValue<string>());
		} catch(Exception ex) when(ex is InvalidOperationException || ex is FormatException) {
			throw new McpToolException($"Argument '{name}' must be an integer (decimal, 0x.. or $.. hex).");
		}
	}

	/// <summary>Reads a number (integer or decimal) given as a JSON number or a string.</summary>
	public static double GetDouble(this JsonObject args, string name, double? defaultValue = null)
	{
		JsonNode? node = args[name];
		if(node == null) {
			return defaultValue ?? throw new McpToolException($"Missing required argument '{name}'.");
		}

		try {
			double value = node.GetValue<double>();
			if(!double.IsNaN(value) && !double.IsInfinity(value)) {
				return value;
			}
		} catch(Exception ex) when(ex is InvalidOperationException || ex is FormatException) { }

		try {
			if(double.TryParse(node.GetValue<string>(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double parsed) && !double.IsNaN(parsed) && !double.IsInfinity(parsed)) {
				return parsed;
			}
		} catch(InvalidOperationException) { }
		throw new McpToolException($"Argument '{name}' must be a number.");
	}

	public static uint GetUInt(this JsonObject args, string name, long? defaultValue = null)
	{
		long value = args.GetInt(name, defaultValue);
		if(value < 0 || value > uint.MaxValue) {
			throw new McpToolException($"Argument '{name}' is out of range.");
		}
		return (uint)value;
	}

	public static List<string> GetStringList(this JsonObject args, string name)
	{
		List<string> list = new();
		JsonNode? node = args[name];
		if(node is JsonArray array) {
			foreach(JsonNode? item in array) {
				if(item != null) {
					list.Add(item.ToString());
				}
			}
		} else if(node != null) {
			//Also accept "a,b,c"
			foreach(string part in node.ToString().Split(new[] { ',', ' ' }, StringSplitOptions.RemoveEmptyEntries)) {
				list.Add(part);
			}
		}
		return list;
	}

	/// <summary>Reads an array argument whose items are objects (missing = empty list).</summary>
	public static List<JsonObject> GetObjectList(this JsonObject args, string name)
	{
		List<JsonObject> list = new();
		JsonNode? node = args[name];
		if(node == null) {
			return list;
		}
		if(node is not JsonArray array) {
			throw new McpToolException($"Argument '{name}' must be an array of objects.");
		}
		foreach(JsonNode? item in array) {
			if(item is not JsonObject obj) {
				throw new McpToolException($"Every item of '{name}' must be an object.");
			}
			list.Add(obj);
		}
		return list;
	}

	public static long ParseNumber(string text)
	{
		text = text.Trim();
		if(text.StartsWith("$")) {
			return long.Parse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
		} else if(text.StartsWith("0x", StringComparison.OrdinalIgnoreCase)) {
			return long.Parse(text.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
		}
		return long.Parse(text, NumberStyles.Integer, CultureInfo.InvariantCulture);
	}
}

/// <param name="Items">For "array" parameters: schema of the items (default: strings).</param>
public readonly record struct McpParam(string Name, string Type, string Description, bool Required = false, JsonObject? Items = null);


