using Avalonia;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Styling;
using Mesen.Config;
using Mesen.Config.Shortcuts;
using Mesen.Localization;
using Mesen.Utilities;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;
using Mesen.Mcp;
using System;
using System.Collections.Generic;

namespace Mesen.ViewModels
{
	public partial class PreferencesConfigViewModel : DisposableViewModel
	{
		[ObservableProperty] public partial PreferencesConfig Config { get; set; }
		[ObservableProperty] public partial PreferencesConfig OriginalConfig { get; set; }

		public McpConfig Mcp { get; } = ConfigManager.Config.Mcp;
		[ObservableProperty] public partial string McpStatus { get; set; } = McpGuiHost.Status;
		[ObservableProperty] public partial string McpCommand { get; set; } = "";

		public IReadOnlyList<string> McpClients => McpClientConfigs.Clients;
		[ObservableProperty] public partial string McpClient { get; set; } = McpClientConfigs.ClaudeCode;

		partial void OnMcpClientChanged(string value)
		{
			RefreshMcpCommand();
		}

		private void RefreshMcpCommand()
		{
			McpCommand = McpClientConfigs.Build(McpClient, Mcp.Port, Mcp.Token, Environment.ProcessPath ?? "Mesen.exe");
		}

		[ObservableProperty] public partial bool McpInstallHttp { get; set; }
		[ObservableProperty] public partial string McpInstallResult { get; set; } = "";

		[RelayCommand]
		public async System.Threading.Tasks.Task InstallMcpToProject()
		{
			string? client = McpInstall.FromDisplayName(McpClient);
			if(client == null) {
				McpInstallResult = ResourceHelper.GetMessage("McpInstallUnsupported");
				return;
			}

			string? folder = await FileDialogHelper.OpenFolder(ApplicationHelper.GetActiveOrMainWindow());
			if(folder == null) {
				return;
			}

			try {
				McpInstall.Result r = McpInstall.Install(new McpInstall.Options(client, folder, Environment.ProcessPath ?? "Mesen.exe", McpInstallHttp, Mcp.Port, Mcp.Token), false);
				McpInstallResult = r.Action == "unchanged" ? ResourceHelper.GetMessage("McpInstallUnchanged", r.Path) : ResourceHelper.GetMessage("McpInstallDone", r.Path);
			} catch(Exception ex) {
				McpInstallResult = ex.Message;
			}
		}

		[RelayCommand]
		public void CopyMcpCommand()
		{
			ApplicationHelper.GetMainWindow()?.Clipboard?.SetTextAsync(McpCommand);
		}

		private void OnMcpStatusChanged()
		{
			Dispatcher.UIThread.Post(() => McpStatus = McpGuiHost.Status);
		}

		[RelayCommand]
		public void GenerateMcpToken()
		{
			Mcp.Token = Convert.ToHexString(System.Security.Cryptography.RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
		}

		protected override void DisposeView()
		{
			McpGuiHost.StatusChanged -= OnMcpStatusChanged;
			Mcp.PropertyChanged -= OnMcpConfigChanged;
		}

		private void OnMcpConfigChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs e)
		{
			RefreshMcpCommand();
		}

		public string DataStorageLocation { get; }
		public bool IsOsx { get; }

		public List<ShortcutKeyInfo> ShortcutKeys { get; set; }

		public PreferencesConfigViewModel()
		{
			Config = ConfigManager.Config.Preferences;
			OriginalConfig = Config.Clone();

			IsOsx = OperatingSystem.IsMacOS();
			DataStorageLocation = ConfigManager.HomeFolder;

			EmulatorShortcut[] displayOrder = new EmulatorShortcut[] {
				EmulatorShortcut.FastForward,
				EmulatorShortcut.ToggleFastForward,
				EmulatorShortcut.Rewind,
				EmulatorShortcut.ToggleRewind,
				EmulatorShortcut.RewindTenSecs,
				EmulatorShortcut.RewindOneMin,

				EmulatorShortcut.Pause,
				EmulatorShortcut.Reset,
				EmulatorShortcut.PowerCycle,
				EmulatorShortcut.ReloadRom,
				EmulatorShortcut.PowerOff,
				EmulatorShortcut.Exit,

				EmulatorShortcut.ToggleRecordVideo,
				EmulatorShortcut.ToggleRecordAudio,
				EmulatorShortcut.ToggleRecordMovie,

				EmulatorShortcut.TakeScreenshot,
				EmulatorShortcut.RunSingleFrame,

				EmulatorShortcut.SetScale1x,
				EmulatorShortcut.SetScale2x,
				EmulatorShortcut.SetScale3x,
				EmulatorShortcut.SetScale4x,
				EmulatorShortcut.SetScale5x,
				EmulatorShortcut.SetScale6x,
				EmulatorShortcut.SetScale7x,
				EmulatorShortcut.SetScale8x,
				EmulatorShortcut.SetScale9x,
				EmulatorShortcut.SetScale10x,
				EmulatorShortcut.ToggleFullscreen,

				EmulatorShortcut.ToggleDebugInfo,
				EmulatorShortcut.ToggleFps,
				EmulatorShortcut.ToggleGameTimer,
				EmulatorShortcut.ToggleFrameCounter,
				EmulatorShortcut.ToggleAlwaysOnTop,
				EmulatorShortcut.ToggleCheats,
				EmulatorShortcut.ToggleOsd,

				EmulatorShortcut.ToggleBgLayer1,
				EmulatorShortcut.ToggleBgLayer2,
				EmulatorShortcut.ToggleBgLayer3,
				EmulatorShortcut.ToggleBgLayer4,
				EmulatorShortcut.ToggleSprites1,
				EmulatorShortcut.ToggleSprites2,
				EmulatorShortcut.EnableAllLayers,

				EmulatorShortcut.ToggleLagCounter,
				EmulatorShortcut.ResetLagCounter,

				EmulatorShortcut.ToggleAudio,
				EmulatorShortcut.IncreaseVolume,
				EmulatorShortcut.DecreaseVolume,

				EmulatorShortcut.PreviousTrack,
				EmulatorShortcut.NextTrack,

				EmulatorShortcut.MaxSpeed,
				EmulatorShortcut.IncreaseSpeed,
				EmulatorShortcut.DecreaseSpeed,

				EmulatorShortcut.OpenFile,

				EmulatorShortcut.InputBarcode,
				EmulatorShortcut.LoadTape,
				EmulatorShortcut.RecordTape,
				EmulatorShortcut.StopRecordTape,

				EmulatorShortcut.MoveToPreviousStateSlot,
				EmulatorShortcut.MoveToNextStateSlot,
				EmulatorShortcut.SaveState,
				EmulatorShortcut.LoadState,

				EmulatorShortcut.SaveStateSlot1,
				EmulatorShortcut.SaveStateSlot2,
				EmulatorShortcut.SaveStateSlot3,
				EmulatorShortcut.SaveStateSlot4,
				EmulatorShortcut.SaveStateSlot5,
				EmulatorShortcut.SaveStateSlot6,
				EmulatorShortcut.SaveStateSlot7,
				EmulatorShortcut.SaveStateSlot8,
				EmulatorShortcut.SaveStateSlot9,
				EmulatorShortcut.SaveStateSlot10,
				EmulatorShortcut.SaveStateToFile,
				EmulatorShortcut.SaveStateDialog,

				EmulatorShortcut.LoadStateSlot1,
				EmulatorShortcut.LoadStateSlot2,
				EmulatorShortcut.LoadStateSlot3,
				EmulatorShortcut.LoadStateSlot4,
				EmulatorShortcut.LoadStateSlot5,
				EmulatorShortcut.LoadStateSlot6,
				EmulatorShortcut.LoadStateSlot7,
				EmulatorShortcut.LoadStateSlot8,
				EmulatorShortcut.LoadStateSlot9,
				EmulatorShortcut.LoadStateSlot10,
				EmulatorShortcut.LoadStateSlotAuto,
				EmulatorShortcut.LoadStateFromFile,
				EmulatorShortcut.LoadStateDialog,
				EmulatorShortcut.LoadLastSession,

				EmulatorShortcut.SelectSaveSlot1,
				EmulatorShortcut.SelectSaveSlot2,
				EmulatorShortcut.SelectSaveSlot3,
				EmulatorShortcut.SelectSaveSlot4,
				EmulatorShortcut.SelectSaveSlot5,
				EmulatorShortcut.SelectSaveSlot6,
				EmulatorShortcut.SelectSaveSlot7,
				EmulatorShortcut.SelectSaveSlot8,
				EmulatorShortcut.SelectSaveSlot9,
				EmulatorShortcut.SelectSaveSlot10
			};

			Dictionary<EmulatorShortcut, ShortcutKeyInfo> shortcuts = new Dictionary<EmulatorShortcut, ShortcutKeyInfo>();
			foreach(ShortcutKeyInfo shortcut in Config.ShortcutKeys) {
				shortcuts[shortcut.Shortcut] = shortcut;
			}

			ShortcutKeys = new List<ShortcutKeyInfo>();
			for(int i = 0; i < displayOrder.Length; i++) {
				if(shortcuts.ContainsKey(displayOrder[i])) {
					ShortcutKeys.Add(shortcuts[displayOrder[i]]);
				}
			}

			RefreshMcpCommand();
			if(Design.IsDesignMode) {
				return;
			}

			McpGuiHost.StatusChanged += OnMcpStatusChanged;
			Mcp.PropertyChanged += OnMcpConfigChanged;

			AddDisposable(ReactiveHelper.RegisterRecursiveObserver(Config, (s, e) => {
				Config.ApplyConfig();
				PreferencesConfig.UpdateTheme();
			}));
		}
	}
}

