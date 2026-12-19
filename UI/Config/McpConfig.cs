using CommunityToolkit.Mvvm.ComponentModel;

namespace Mesen.Config;

/// <summary>Settings of the MCP server that runs inside the GUI (Preferences > MCP).</summary>
public partial class McpConfig : ObservableObject
{
	[ObservableProperty] public partial bool Enabled { get; set; } = false;
	[ObservableProperty] public partial int Port { get; set; } = 8765;
	[ObservableProperty] public partial string Token { get; set; } = "";

	/// <summary>When false, tools that change the emulation state (write_memory, load_state, set_input, ...) are disabled.</summary>
	[ObservableProperty] public partial bool AllowControl { get; set; } = true;
}
