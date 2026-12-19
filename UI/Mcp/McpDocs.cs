using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;

namespace Mesen.Mcp;

/// <summary>One heading of a markdown page and the text up to the next heading.</summary>
public sealed record McpDocSection(string Path, string Heading, int Level, string Body, int Start, int End);

/// <summary>A search result: where it is, how well it matches and a short excerpt.</summary>
public sealed record McpDocHit(string Path, string Heading, double Score, string Snippet);

/// <summary>
/// The agent knowledge base (markdown pages under docs/agents): splits pages into sections by heading,
/// searches them and returns whole pages or single sections. Pure logic, no emulator dependencies.
/// </summary>
public sealed class McpDocIndex
{
	private readonly Dictionary<string, string> _pages = new(StringComparer.OrdinalIgnoreCase);
	private readonly List<string> _order = new();
	private readonly List<McpDocSection> _sections = new();

	public McpDocIndex(IEnumerable<(string Path, string Markdown)> pages)
	{
		foreach((string path, string markdown) in pages.OrderBy(p => p.Path, StringComparer.Ordinal)) {
			string text = markdown.Replace("\r\n", "\n");
			_pages[path] = text;
			_order.Add(path);
			Split(path, text);
		}
	}

	public IReadOnlyList<string> Paths => _order;

	public bool Has(string path) => _pages.ContainsKey(Normalize(path));

	public IReadOnlyList<McpDocSection> Sections => _sections;

	private static string Normalize(string path) => path.Replace('\\', '/').TrimStart('/');

	private void Split(string path, string text)
	{
		List<(string Heading, int Level, int Start)> heads = new();
		bool inFence = false;
		int pos = 0;
		foreach(string line in text.Split('\n')) {
			string t = line.TrimStart();
			if(t.StartsWith("```") || t.StartsWith("~~~")) {
				inFence = !inFence;
			} else if(!inFence && line.StartsWith("#")) {
				int level = 0;
				while(level < line.Length && line[level] == '#') { level++; }
				if(level <= 6 && level < line.Length && line[level] == ' ') {
					heads.Add((line.Substring(level + 1).Trim(), level, pos));
				}
			}
			pos += line.Length + 1;
		}

		//Text before the first heading belongs to a section named after the page
		int firstStart = heads.Count > 0 ? heads[0].Start : text.Length;
		if(text.Substring(0, Math.Min(firstStart, text.Length)).Trim().Length > 0) {
			_sections.Add(new McpDocSection(path, path, 0, text.Substring(0, Math.Min(firstStart, text.Length)), 0, Math.Min(firstStart, text.Length)));
		}
		for(int i = 0; i < heads.Count; i++) {
			int end = i + 1 < heads.Count ? heads[i + 1].Start : text.Length;
			_sections.Add(new McpDocSection(path, heads[i].Heading, heads[i].Level, text.Substring(heads[i].Start, Math.Max(0, end - heads[i].Start)), heads[i].Start, end));
		}
	}

	private static List<string> Terms(string query)
	{
		StringBuilder sb = new();
		List<string> terms = new();
		foreach(char c in query.ToLowerInvariant()) {
			if(char.IsLetterOrDigit(c) || c is '_' or '.') {
				sb.Append(c);
			} else if(sb.Length > 0) {
				terms.Add(sb.ToString().Trim('.'));
				sb.Clear();
			}
		}
		if(sb.Length > 0) {
			terms.Add(sb.ToString().Trim('.'));
		}
		return terms.Where(t => t.Length > 0).Distinct().ToList();
	}

	/// <summary>Best matching sections, best first. Headings and page names weigh more than body text; matching every term counts double.</summary>
	public List<McpDocHit> Search(string query, int max)
	{
		List<string> terms = Terms(query ?? "");
		if(terms.Count == 0) {
			throw new McpToolException("'query' is empty: give one or more words, e.g. a function, tool or register name.");
		}

		List<(McpDocSection Section, double Score, string Lower)> scored = new();
		foreach(McpDocSection s in _sections) {
			string heading = s.Heading.ToLowerInvariant();
			string body = s.Body.ToLowerInvariant();
			string path = s.Path.ToLowerInvariant();
			double score = 0;
			int matched = 0;
			foreach(string term in terms) {
				double termScore = 0;
				if(heading == term || heading.EndsWith("." + term)) {
					termScore += 12;
				} else if(heading.Contains(term)) {
					termScore += 6;
				}
				if(path.Contains(term)) {
					termScore += 2;
				}
				int count = 0;
				for(int i = body.IndexOf(term, StringComparison.Ordinal); i >= 0 && count < 5; i = body.IndexOf(term, i + term.Length, StringComparison.Ordinal)) {
					count++;
				}
				termScore += count;
				if(termScore > 0) {
					matched++;
				}
				score += termScore;
			}
			if(matched == 0) {
				continue;
			}
			if(matched == terms.Count) {
				score *= 2;
			}
			scored.Add((s, score, body));
		}

		return scored
			.OrderByDescending(x => x.Score)
			.Take(Math.Max(1, max))
			.Select(x => new McpDocHit(x.Section.Path, x.Section.Heading, Math.Round(x.Score, 1), Snippet(x.Section.Body, x.Lower, terms)))
			.ToList();
	}

	private static string Snippet(string body, string lower, List<string> terms)
	{
		int at = -1;
		foreach(string term in terms) {
			int i = lower.IndexOf(term, StringComparison.Ordinal);
			if(i >= 0 && (at < 0 || i < at)) {
				at = i;
			}
		}
		int start = Math.Max(0, at - 60);
		int length = Math.Min(body.Length - start, 220);
		string snippet = body.Substring(start, Math.Max(0, length)).Replace('\n', ' ').Trim();
		while(snippet.Contains("  ")) {
			snippet = snippet.Replace("  ", " ");
		}
		return (start > 0 ? "..." : "") + snippet + (start + length < body.Length ? "..." : "");
	}

	/// <summary>Whole page, or one section (matched by heading, case-insensitive; exact first, then "contains") with its subsections.</summary>
	public string Read(string path, string? section = null)
	{
		string key = Normalize(path);
		if(!_pages.TryGetValue(key, out string? text)) {
			string close = _order.FirstOrDefault(p => p.EndsWith("/" + key, StringComparison.OrdinalIgnoreCase) || p.Equals(key + ".md", StringComparison.OrdinalIgnoreCase)) ?? "";
			throw new McpToolException($"No document '{path}'." + (close.Length > 0 ? $" Did you mean '{close}'?" : " Available: " + string.Join(", ", _order)));
		}
		if(string.IsNullOrWhiteSpace(section)) {
			return text;
		}

		string actualPath = _order.First(p => p.Equals(key, StringComparison.OrdinalIgnoreCase));
		List<McpDocSection> inPage = _sections.Where(s => s.Path == actualPath).ToList();
		McpDocSection? match = inPage.FirstOrDefault(s => s.Heading.Equals(section.Trim(), StringComparison.OrdinalIgnoreCase))
			?? inPage.FirstOrDefault(s => s.Heading.Contains(section.Trim(), StringComparison.OrdinalIgnoreCase));
		if(match == null) {
			throw new McpToolException($"No section '{section}' in {actualPath}. Sections: " + string.Join("; ", inPage.Select(s => s.Heading).Take(40)));
		}

		int end = match.End;
		int index = inPage.IndexOf(match);
		for(int i = index + 1; i < inPage.Count && inPage[i].Level > match.Level && match.Level > 0; i++) {
			end = inPage[i].End;
		}
		return text.Substring(match.Start, end - match.Start).TrimEnd() + "\n";
	}
}
