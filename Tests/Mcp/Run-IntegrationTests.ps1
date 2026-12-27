<#
.SYNOPSIS
  End-to-end tests for the MesenCE MCP server (headless HTTP + stdio, and optionally the GUI).

.DESCRIPTION
  Generates a tiny NES test ROM (no binary is committed), starts Mesen.exe as an MCP server, drives it with
  JSON-RPC and checks the results. Exit code 0 = all passed.

  Needs a built Release (see COMPILING.md / MCP.md): bin\win-x64\Release\Mesen.exe + MesenCore.dll.

  The ROM: RESET enables NMI and loops forever; the NMI handler does INC $00, so RAM[0] counts frames.
#>
param(
	[string]$Exe = (Join-Path $PSScriptRoot "..\..\bin\win-x64\Release\Mesen.exe"),
	[int]$Port = 18765,
	[string]$RomsDir = (Join-Path $PSScriptRoot "..\..\roms")
)

$ErrorActionPreference = "Stop"
$Exe = (Resolve-Path $Exe).Path
$work = Join-Path ([IO.Path]::GetTempPath()) ("mesen-mcp-tests-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $work | Out-Null

$script:passed = 0
$script:failed = @()

function Check([string]$name, [bool]$condition, [string]$detail = "") {
	if ($condition) { $script:passed++; Write-Host "  ok   $name" }
	else { $script:failed += $name; Write-Host "  FAIL $name $detail" -ForegroundColor Red }
}

# ---- ROM ------------------------------------------------------------------------------------------------
. (Join-Path $PSScriptRoot "TestRoms.ps1")
$rom = Join-Path $work "test.nes"
New-TestRom $rom
$padRom = Join-Path $work "pad.nes"
New-TestRom $padRom -ReadPad

$gbRom = Join-Path $work "test.gb";  New-TestGbRom $gbRom
$snesRom = Join-Path $work "test.sfc"; New-TestSnesRom $snesRom

# ---- JSON-RPC helpers -------------------------------------------------------------------------------------
$script:nextId = 1
function New-Request([string]$method, $params) {
	$script:nextId++
	return (@{ jsonrpc = "2.0"; id = $script:nextId; method = $method; params = $params } | ConvertTo-Json -Depth 10 -Compress)
}

# Transport abstraction: $script:send is a scriptblock taking a JSON string and returning the response object
function Invoke-Mcp([string]$method, $params = @{}) {
	return (& $script:send (New-Request $method $params))
}
function Invoke-Tool([string]$name, $arguments = @{}) {
	$r = Invoke-Mcp "tools/call" @{ name = $name; arguments = $arguments }
	return $r
}
function Get-Text($r) { return ($r.result.content | Where-Object { $_.type -eq "text" } | ForEach-Object { $_.text }) -join "`n" }
function Get-Json($r) { return (Get-Text $r) | ConvertFrom-Json }

# ---- FC-LINK: two Famicoms connected through their expansion ports ----------------------------------------
# link_test.nes (Tests\Mcp\FcLink, built by Build.ps1) exchanges bytes over the cable and reports in RAM:
# $01 role (1 master, 2 slave, 3 loopback), $02 state (2 running, 3 no partner), $03-05 bytes, $06 errors, $08 timeouts,
# $0B/$0C joypads, $0D handshakes, $0F failed handshakes, $10 lines at boot.
function Get-LinkRam([int]$console = 1) {
	$h = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0; length = 18; console = $console })).hex -split " "
	$b = $h | ForEach-Object { [Convert]::ToInt32($_, 16) }
	[pscustomobject]@{
		Role = $b[1]; State = $b[2]; Bytes = $b[3] + 256 * $b[4] + 65536 * $b[5]; Errors = $b[6] + 256 * $b[7]; Timeouts = $b[8] + 256 * $b[9]
		Pad1 = $b[11]; Pad2 = $b[12]; Handshakes = $b[13]; Retries = $b[15]; Boot = $b[16]; Hex = ($h[1..15] -join " ")
	}
}
function Invoke-LinkLoad([string]$mode, [int]$offset = 0, [int]$master = 1, [string]$path = $linkRom) {
	Invoke-Tool "load_rom" @{ path = $path; fc_link = $mode; fc_link_offset = $offset; fc_link_master = $master }
}
function Invoke-LinkBytes([int]$count) {
	Invoke-Tool "run_until" @{ max_frames = 3000; conditions = @(@{ type = "NesInternalRam"; address = 3; size = 2; op = "ge"; value = $count }) }
}

function Test-FcLink {
	Write-Host "[fc-link]"
	$linkRom = Join-Path $PSScriptRoot "FcLink\link_test.nes"
	$tools = (Invoke-Mcp "tools/list").result.tools
	Check "get_link_status is registered and read-only" (@($tools | Where-Object { $_.name -eq "get_link_status" -and $_.annotations.readOnlyHint }).Count -eq 1)

	# loopback plug: every byte value comes back unchanged
	Invoke-LinkLoad "loopback" | Out-Null
	Invoke-LinkBytes 600 | Out-Null
	$a = Get-LinkRam
	Check "loopback: the plug is recognized and 256 byte values come back unchanged" ($a.Role -eq 3 -and $a.Bytes -ge 600 -and $a.Errors -eq 0 -and $a.Timeouts -eq 0) $a.Hex
	$s = Get-Json (Invoke-Tool "get_link_status")
	Check "get_link_status: loopback has one console" ($s.mode -eq "loopback" -and @($s.consoles).Count -eq 1 -and $s.consoles[0].role -eq "master")
	$r = Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0; console = 2 }
	Check "read_memory console=2 in loopback is an error" ($r.result.isError -eq $true)

	# two consoles, different power-on delays
	foreach ($offset in 0, 1, 7, 14890, 29000) {
		Invoke-LinkLoad "two_consoles" $offset | Out-Null
		Invoke-LinkBytes 10000 | Out-Null
		$a = Get-LinkRam 1; $b = Get-LinkRam 2
		Check "two consoles, offset $offset : 10000 bytes without errors or timeouts" ($a.Role -eq 1 -and $b.Role -eq 2 -and $a.Bytes -ge 10000 -and $b.Bytes -ge 9990 -and ($a.Errors + $a.Timeouts + $b.Errors + $b.Timeouts) -eq 0 -and $a.Handshakes -eq 1 -and $b.Handshakes -eq 1) "($($a.Hex) / $($b.Hex))"
	}
	$s = Get-Json (Invoke-Tool "get_link_status" @{ trace = 20 })
	$cycles = @($s.trace | ForEach-Object { $_.cycle })
	Check "get_link_status: two consoles with roles, delay and a trace in time order" ($s.mode -eq "two_consoles" -and $s.offset_cycles -eq 29000 -and $s.consoles[0].role -eq "master" -and $s.consoles[1].role -eq "slave" -and $cycles.Count -eq 20 -and (($cycles | Sort-Object) -join ",") -eq ($cycles -join ",") -and @($s.trace | Where-Object { $_.console -eq 2 }).Count -gt 0) ($s | ConvertTo-Json -Compress -Depth 4)
	$r = Invoke-Tool "get_link_status" @{ trace = 100000 }
	Check "get_link_status rejects a too long trace" ($r.result.isError -eq $true)

	Invoke-LinkLoad "two_consoles" 14890 2 | Out-Null
	Invoke-LinkBytes 2000 | Out-Null
	$a = Get-LinkRam 1; $b = Get-LinkRam 2
	Check "fc_link_master=2: the second console is the master" ($a.Role -eq 2 -and $b.Role -eq 1 -and $a.Bytes -ge 2000 -and ($a.Errors + $a.Timeouts + $b.Errors + $b.Timeouts) -eq 0) "($($a.Hex) / $($b.Hex))"
	$r = Invoke-Tool "load_rom" @{ path = $linkRom }
	Check "load_rom without fc_link keeps the cable settings" ((Get-Json (Invoke-Tool "get_link_status")).consoles[1].role -eq "master")

	# no cable
	Invoke-LinkLoad "off" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 300 } | Out-Null
	$a = Get-LinkRam
	Check "without the cable the ROM sees 000, keeps trying and does not hang" ($a.Boot -eq 0 -and $a.State -eq 3 -and $a.Bytes -eq 0 -and $a.Retries -gt 0) $a.Hex
	Check "get_link_status without a cable reports off" ((Get-Json (Invoke-Tool "get_link_status")).mode -eq "off")
	$r = Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0; console = 2 }
	Check "read_memory console=2 without the cable is an error" ($r.result.isError -eq $true)

	# save state in the middle of the traffic, both consoles come back exactly
	Invoke-LinkLoad "two_consoles" 7 | Out-Null
	Invoke-Tool "run_frames" @{ frames = 100 } | Out-Null
	Invoke-Tool "save_state" @{ slot = "link" } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 300 } | Out-Null
	$first = (Get-LinkRam 1).Hex + " / " + (Get-LinkRam 2).Hex
	Invoke-Tool "load_state" @{ slot = "link" } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 300 } | Out-Null
	$second = (Get-LinkRam 1).Hex + " / " + (Get-LinkRam 2).Hex
	Check "a state saved mid-transfer replays identically on both consoles" ($first -eq $second) "($first) vs ($second)"

	Invoke-Tool "reset" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 100 } | Out-Null
	$a = Get-LinkRam 1; $b = Get-LinkRam 2
	Check "after a reset both consoles shake hands again" ($a.Handshakes -eq 1 -and $b.Handshakes -eq 1 -and $a.Bytes -gt 0 -and ($a.Errors + $a.Timeouts + $b.Errors + $b.Timeouts) -eq 0) "($($a.Hex) / $($b.Hex))"

	# each console has its own player
	Invoke-Tool "set_input" @{ buttons = @("a"); frames = 5; port = 0 } | Out-Null
	$a = Get-LinkRam 1; $b = Get-LinkRam 2
	Check "set_input port 0 reaches only the first console" ($a.Pad1 -eq 128 -and $b.Pad1 -eq 0 -and $a.Pad2 -eq 0) "($($a.Hex) / $($b.Hex))"
	Invoke-Tool "run_frames" @{ frames = 3 } | Out-Null
	$h0 = (Get-Json (Invoke-Tool "get_screen_hash")).hash
	Invoke-Tool "set_input" @{ buttons = @("a"); frames = 5; port = 1 } | Out-Null
	$a = Get-LinkRam 1; $b = Get-LinkRam 2
	Check "set_input port 1 reaches only the second console" ($a.Pad1 -eq 0 -and $a.Pad2 -eq 0 -and $b.Pad1 -eq 128) "($($a.Hex) / $($b.Hex))"
	Check "get_screen_hash includes the second screen" ((Get-Json (Invoke-Tool "get_screen_hash")).hash -ne $h0)
	$img = @((Invoke-Tool "screenshot").result.content | Where-Object { $_.type -eq "image" })
	$png = [Convert]::FromBase64String($img[0].data)
	Check "screenshot shows both screens side by side" (($png[18] * 256 + $png[19]) -eq 512)

	# movies remember the cable
	$mmo = Join-Path $work "link.mmo"
	Invoke-LinkLoad "two_consoles" 29000 | Out-Null
	Invoke-Tool "movie_record" @{ path = $mmo; from = "power_on" } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 30 } | Out-Null
	Invoke-Tool "set_input" @{ buttons = @("b"); frames = 10; port = 1 } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 30 } | Out-Null
	Invoke-Tool "movie_stop" | Out-Null
	$recorded = (Get-LinkRam 1).Hex + " / " + (Get-LinkRam 2).Hex
	Invoke-LinkLoad "off" | Out-Null
	Invoke-Tool "movie_play" @{ path = $mmo } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 70 } | Out-Null
	$s = Get-Json (Invoke-Tool "get_link_status")
	$played = (Get-LinkRam 1).Hex + " / " + (Get-LinkRam 2).Hex
	Check "a movie turns the cable on by itself and replays identically" ($s.mode -eq "two_consoles" -and $s.offset_cycles -eq 29000 -and $played -eq $recorded) "($recorded) vs ($played)"
	Invoke-Tool "movie_stop" | Out-Null

	# states of one and two consoles are not interchangeable
	$twoState = Join-Path $work "two.mss"; $oneState = Join-Path $work "one.mss"
	Invoke-LinkLoad "two_consoles" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 30 } | Out-Null
	Invoke-Tool "save_state" @{ path = $twoState } | Out-Null
	Invoke-LinkLoad "off" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 60 } | Out-Null
	Invoke-Tool "save_state" @{ path = $oneState } | Out-Null
	$r = Invoke-Tool "load_state" @{ path = $twoState }
	Check "load_state of a two-console state into one console is an error" ($r.result.isError -eq $true -and (Get-Json (Invoke-Tool "get_status")).frame_count -ge 60)
	Invoke-LinkLoad "two_consoles" | Out-Null
	$r = Invoke-Tool "load_state" @{ path = $oneState }
	Check "load_state of a one-console state into two consoles is an error" ($r.result.isError -eq $true)

	# battery-backed memory: one file per console
	$battRom = Join-Path $work ("linkbatt" + [Guid]::NewGuid().ToString("N") + ".nes")
	$bytes = [IO.File]::ReadAllBytes($linkRom); $bytes[6] = $bytes[6] -bor 2; [IO.File]::WriteAllBytes($battRom, $bytes)
	Invoke-LinkLoad "two_consoles" 0 1 $battRom | Out-Null
	Invoke-Tool "run_frames" @{ frames = 60 } | Out-Null
	Invoke-LinkLoad "off" | Out-Null
	$saveBase = Join-Path (Split-Path $Exe) ("Saves\NES\" + [IO.Path]::GetFileNameWithoutExtension($battRom))
	$ok = (Test-Path "$saveBase.sav") -and (Test-Path "$saveBase.p2.sav")
	if ($ok) {
		$ok = [IO.File]::ReadAllBytes("$saveBase.sav")[1] -eq 1 -and [IO.File]::ReadAllBytes("$saveBase.p2.sav")[1] -eq 2
	}
	Check "battery memory is saved per console (.sav and .p2.sav)" $ok
	Remove-Item "$saveBase.sav", "$saveBase.p2.sav" -ErrorAction SilentlyContinue

	# errors
	foreach ($bad in @{ fc_link = "usb" }, @{ fc_link_master = 3 }, @{ fc_link_offset = -1 }) {
		$r = Invoke-Tool "load_rom" (@{ path = $linkRom } + $bad)
		Check "load_rom rejects $($bad.Keys) = $($bad.Values)" ($r.result.isError -eq $true)
	}
	$r = Invoke-LinkLoad "two_consoles" 0 1 $gbRom
	Check "load_rom with fc_link on a Game Boy ROM is an error" ($r.result.isError -eq $true)
	Invoke-Tool "load_rom" @{ path = $linkRom } | Out-Null
	Check "the failed load restored the previous cable setting" ((Get-Json (Invoke-Tool "get_link_status")).mode -eq "off")
	Invoke-LinkLoad "two_consoles" | Out-Null
	$r = Invoke-Tool "read_memory" @{ type = "NesPrgRom"; address = 0; console = 2 }
	Check "read_memory console=2 only reads NesMemory and NesInternalRam" ($r.result.isError -eq $true)
	Invoke-LinkLoad "off" | Out-Null
}

# ---- shared scenario ------------------------------------------------------------------------------------
function Test-Scenario([string]$label) {
	Write-Host "[$label]"

	$init = Invoke-Mcp "initialize" @{ protocolVersion = "2025-06-18"; capabilities = @{}; clientInfo = @{ name = "tests"; version = "1" } }
	Check "initialize returns server info" ($init.result.serverInfo.name -eq "mesence")
	Check "initialize advertises resources and prompts" ($null -ne $init.result.capabilities.resources -and $null -ne $init.result.capabilities.prompts)

	$tools = (Invoke-Mcp "tools/list").result.tools.name
	foreach ($t in "load_rom", "run_frames", "screenshot", "read_memory", "write_memory", "set_input", "evaluate",
		"disassemble", "get_cpu_state", "step", "set_breakpoint", "run_until_break", "save_state", "load_state",
		"set_watch", "get_watch", "clear_watch", "run_until", "memory_search_start", "memory_search_filter", "memory_search_results",
		"list_state_slots", "delete_state_slot", "get_screen_text", "get_screen_hash",
		"search_bytes", "memory_snapshot", "memory_diff", "list_snapshots", "delete_snapshot", "search_docs", "read_doc") {
		Check "tool registered: $t" ($tools -contains $t)
	}

	# resources and prompts
	$res = (Invoke-Mcp "resources/list").result.resources.uri
	Check "resources/list offers the guide, status, buttons and labels" (($res -contains "mesen://guide") -and ($res -contains "mesen://status") -and ($res -contains "mesen://buttons") -and ($res -contains "mesen://labels")) ($res -join ",")
	$g = (Invoke-Mcp "resources/read" @{ uri = "mesen://guide" }).result.contents[0]
	Check "resources/read mesen://guide returns the markdown guide" ($g.mimeType -eq "text/markdown" -and $g.text -like "*run_until*")
	$b = (Invoke-Mcp "resources/read" @{ uri = "mesen://buttons" }).result.contents[0]
	Check "resources/read mesen://buttons lists the button names" ($b.text -like "*select*")
	$st0 = ((Invoke-Mcp "resources/read" @{ uri = "mesen://status" }).result.contents[0].text) | ConvertFrom-Json
	Check "resources/read mesen://status works without a ROM" ($st0.rom_loaded -eq $false)
	$lb = (Invoke-Mcp "resources/read" @{ uri = "mesen://labels" }).result.contents[0]
	Check "resources/read mesen://labels is empty without a ROM" ($lb.text -eq "")
	$r = Invoke-Mcp "resources/read" @{ uri = "mesen://nope" }
	Check "resources/read of an unknown uri is an error" ($null -ne $r.error -and $r.error.code -eq -32002)
	$pr = (Invoke-Mcp "prompts/list").result.prompts.name
	Check "prompts/list offers find_ram_value, playtest and analyze_routine" (($pr -contains "find_ram_value") -and ($pr -contains "playtest") -and ($pr -contains "analyze_routine")) ($pr -join ",")
	$p = (Invoke-Mcp "prompts/get" @{ name = "playtest"; arguments = @{ goal = "reach the castle" } }).result.messages[0]
	Check "prompts/get fills in the arguments" ($p.role -eq "user" -and $p.content.text -like "*reach the castle*" -and $p.content.text -like "*set_watch*")
	$r = Invoke-Mcp "prompts/get" @{ name = "playtest" }
	Check "prompts/get without a required argument is an error" ($null -ne $r.error -and $r.error.code -eq -32602)
	$r = Invoke-Mcp "prompts/get" @{ name = "nope" }
	Check "prompts/get of an unknown prompt is an error" ($null -ne $r.error)

	$r = Invoke-Tool "get_status"
	Check "no ROM before load_rom" ((Get-Json $r).rom_loaded -eq $false)
	$r = Invoke-Tool "search_bytes" @{ type = "NesInternalRam"; pattern = "AA" }
	Check "search_bytes without a ROM is an error" ($r.result.isError -eq $true)
	$r = Invoke-Tool "memory_snapshot" @{ name = "x"; type = "NesInternalRam" }
	Check "memory_snapshot without a ROM is an error" ($r.result.isError -eq $true)

	Test-DocsWithoutRom

	$r = Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0; length = 1 }
	Check "read_memory without ROM is an error" ($r.result.isError -eq $true)

	$r = Invoke-Tool "load_rom" @{ path = $rom }
	$st = Get-Json $r
	Check "load_rom loads the NES ROM" ($st.rom_loaded -eq $true -and $st.console -eq "Nes")
	Check "emulator is paused after load_rom" ($st.paused -eq $true)

	$r = Invoke-Tool "load_rom" @{ path = (Join-Path $work "missing.nes") }
	Check "load_rom with a missing file is an error" ($r.result.isError -eq $true)

	# run_frames is exact and deterministic: the NMI handler increments RAM[0] once per frame
	$before = (Get-Json (Invoke-Tool "get_status")).frame_count
	$st = Get-Json (Invoke-Tool "run_frames" @{ frames = 10 })
	Check "run_frames advances exactly 10 frames" (($st.frame_count - $before) -eq 10) "(got $($st.frame_count - $before))"
	Check "emulator is paused after run_frames" ($st.paused -eq $true)
	Check "debugger is not started by load_rom/run_frames (lazy)" ($st.debugger_active -eq $false) "(debugger_active=$($st.debugger_active))"

	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0; length = 4 })
	$counter = [Convert]::ToInt32(($mem.hex -split " ")[0], 16)
	Check "NMI ran once per frame (RAM[0] counter)" ($counter -ge 8 -and $counter -le 10) "(counter=$counter)"
	# Playing the game does not need the debugger (it halves emulation speed): RAM access and input go through the core directly
	Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$20'; hex = "5A A5" } | Out-Null
	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = '$20'; length = 2 })
	Check "write_memory/read_memory of console RAM work without the debugger" ($mem.hex -eq "5A A5") "(got $($mem.hex))"
	Invoke-Tool "set_input" @{ buttons = @("a"); frames = 1 } | Out-Null
	$types = (Get-Json (Invoke-Tool "list_memory_types")).memory_types
	Check "list_memory_types without the debugger includes CPU address spaces" (@($types | Where-Object { $_.type -eq "NesMemory" -and $_.size -eq 65536 }).Count -eq 1 -and @($types | Where-Object { $_.type -eq "NesInternalRam" }).Count -eq 1) ($types | ConvertTo-Json -Compress)
	$st = Get-Json (Invoke-Tool "get_status")
	Check "read/write_memory, set_input and list_memory_types do not start the debugger" ($st.debugger_active -eq $false) "(debugger_active=$($st.debugger_active))"
	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesMemory"; address = '$20'; length = 2 })
	Check "read_memory of a CPU address space works without the debugger" ($mem.hex -eq "5A A5" -and (Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false) "(got $($mem.hex))"
	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesMemory"; address = '$820'; length = 2 })
	Check "read_memory follows RAM mirrors in a CPU address space" ($mem.hex -eq "5A A5") "(got $($mem.hex))"
	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesMemory"; address = '$C000'; length = 4 })
	$prg = Get-Json (Invoke-Tool "read_memory" @{ type = "NesPrgRom"; address = 0; length = 4 })
	Check "read_memory of mapped ROM in a CPU address space matches the PRG (16 KB PRG is mirrored)" ($mem.hex -eq $prg.hex -and (Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false) "(cpu $($mem.hex) prg $($prg.hex))"
	Invoke-Tool "write_memory" @{ type = "NesMemory"; address = '$30'; hex = "C3" } | Out-Null
	Check "write_memory to a CPU address space writes the RAM without the debugger" ((Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = '$30' })).hex -eq "C3" -and (Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false)
	$r = Invoke-Tool "read_memory" @{ type = "NesMemory"; address = '$FFFFF'; length = 1 }
	Check "read_memory outside a CPU address space is an error" ($r.result.isError -eq $true)
	$null = Invoke-Tool "get_pc"
	$st = Get-Json (Invoke-Tool "get_status")
	Check "debugger starts on first debug tool use and emulator stays paused" ($st.debugger_active -eq $true -and $st.paused -eq $true) "(debugger_active=$($st.debugger_active) paused=$($st.paused))"
	$f1 = $st.frame_count; Start-Sleep -Milliseconds 300
	Check "no frames run while paused after debugger start" ((Get-Json (Invoke-Tool "get_status")).frame_count -eq $f1)
	# Regression: without the debugger the pause used to take effect mid-frame, making the frame count off by +-1
	$bad = 0
	for ($i = 0; $i -lt 12; $i++) {
		$a = (Get-Json (Invoke-Tool "get_status")).frame_count
		$b = (Get-Json (Invoke-Tool "run_frames" @{ frames = 7 })).frame_count
		if (($b - $a) -ne 7) { $bad++ }
	}
	Check "run_frames is exact on 12 consecutive calls" ($bad -eq 0) "($bad calls were off)"

	$r = Invoke-Tool "run_frames" @{ frames = 0 }
	Check "run_frames rejects 0 frames" ($r.result.isError -eq $true)

	# regression: run_frames used to clear a fast-forward that was already on (user hotkey, FDS fast-forward on load)
	Invoke-Tool "resume" @{ max_speed = $true } | Out-Null
	Invoke-Tool "pause" | Out-Null
	Check "resume max_speed=true turns fast-forward on" ((Get-Json (Invoke-Tool "get_status")).max_speed -eq $true)
	Invoke-Tool "run_frames" @{ frames = 3 } | Out-Null
	Check "run_frames keeps a fast-forward that was already on" ((Get-Json (Invoke-Tool "get_status")).max_speed -eq $true)
	Invoke-Tool "resume" @{ max_speed = $false } | Out-Null
	Invoke-Tool "pause" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 3 } | Out-Null
	Check "resume max_speed=false turns it off, run_frames leaves it off" ((Get-Json (Invoke-Tool "get_status")).max_speed -eq $false)

	$r = Invoke-Tool "get_log" @{ max_chars = -1 }
	Check "get_log rejects a negative max_chars" ($r.result.isError -eq $true -and (Get-Text $r) -like "*max_chars*") (Get-Text $r)

	# memory write / read back, number formats
	Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$10'; hex = "DE AD BE EF" } | Out-Null
	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = "0x10"; length = 4 })
	Check "write_memory / read_memory round trip" ($mem.hex -eq "DE AD BE EF") "(got $($mem.hex))"
	$r = Invoke-Tool "read_memory" @{ type = "NoSuchMemory"; address = 0 }
	Check "read_memory rejects an unknown memory type" ($r.result.isError -eq $true)

	# CPU address space: the vectors we wrote
	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesMemory"; address = '$FFFA'; length = 6 })
	Check "reset/NMI vectors readable via NesMemory" ($mem.hex -eq "20 C0 00 C0 00 C0") "(got $($mem.hex))"

	# debugger tools
	$ev = Get-Json (Invoke-Tool "evaluate" @{ expression = "[`$10] + 1" })
	Check "evaluate reads memory ([`$10] + 1 = 0xDF)" ($ev.value -eq 0xDF) "(got $($ev.value))"
	# Only code that has been executed is reliably decoded (the NMI handler ran during the 10 frames above)
	$dis = Get-Json (Invoke-Tool "disassemble" @{ address = '$C020'; rows = 3 })
	Check "disassemble decodes the executed NMI handler (INC, RTI)" (@($dis.lines | Where-Object { $_.text -like "INC*" }).Count -ge 1 -and @($dis.lines | Where-Object { $_.text -like "RTI*" }).Count -ge 1) ("(got " + ($dis | ConvertTo-Json -Compress -Depth 5) + ")")
	$cpu = Get-Json (Invoke-Tool "get_cpu_state")
	Check "get_cpu_state returns registers" ($null -ne $cpu.registers.PC -and $null -ne $cpu.registers.SP)
	# linear disassembly works on code that was never executed, and reports which lines are verified
	$dis = Get-Json (Invoke-Tool "disassemble" @{ address = '$C040'; rows = 3 })
	$txt = @($dis.lines | ForEach-Object { $_.text.Trim() })
	Check "linear disassemble decodes never-executed code" ($txt.Count -eq 3 -and $txt[0] -eq 'LDA #$01' -and $txt[1] -eq 'STA $0200' -and $txt[2] -eq 'RTS') ("(got " + ($txt -join " | ") + ")")
	Check "never-executed lines are marked verified=false" (@($dis.lines | Where-Object { $_.verified -eq $false }).Count -eq 3)
	# The debugger is lazy: only code executed after it started is marked verified, so run the NMI handler again
	Invoke-Tool "run_frames" @{ frames = 2 } | Out-Null
	$dis = Get-Json (Invoke-Tool "disassemble" @{ address = '$C020'; rows = 2 })
	Check "executed lines are marked verified=true" (@($dis.lines | Where-Object { $_.verified -eq $true }).Count -eq 2)
	$dis = Get-Json (Invoke-Tool "disassemble" @{ address = '$C000'; rows = 3 })
	Check "linear disassemble starts exactly at the requested address" ($dis.lines[0].address -eq "0xC000" -and $dis.lines[0].text.Trim() -eq "SEI") ("(got " + ($dis.lines[0] | ConvertTo-Json -Compress) + ")")
	$dis = Get-Json (Invoke-Tool "disassemble" @{ address = '$C020'; rows = 3; mode = "listing" })
	Check "listing mode still works" ($dis.mode -eq "listing" -and @($dis.lines).Count -ge 1)
	$r = Invoke-Tool "disassemble" @{ address = '$C000'; mode = "bogus" }
	Check "disassemble rejects an unknown mode" ($r.result.isError -eq $true)

	# breakpoint on the NMI handler
	$bp = Get-Json (Invoke-Tool "set_breakpoint" @{ address = '$C020' })
	Check "set_breakpoint returns an id" ($bp.id -ge 1)
	$lst = Get-Json (Invoke-Tool "list_breakpoints")
	Check "list_breakpoints lists it" (@($lst.breakpoints).Count -eq 1)
	$brk = Get-Json (Invoke-Tool "run_until_break" @{ timeout_ms = 5000 })
	Check "run_until_break stops at the NMI handler" ($brk.stopped_by -eq "Breakpoint" -and $brk.pc -eq "0xC020") "(got $($brk.stopped_by) $($brk.pc))"
	Check "run_until_break reports the MCP breakpoint id" ($brk.breakpoint_id -eq $bp.id) ($brk | ConvertTo-Json -Compress)
	$stack = Get-Json (Invoke-Tool "get_callstack")
	Check "callstack shows the NMI frame" (@($stack.frames | Where-Object { $_.flags -like "*Nmi*" }).Count -ge 1) ("(got " + ($stack | ConvertTo-Json -Compress -Depth 5) + ")")
	$stp = Get-Json (Invoke-Tool "step" @{ count = 1 })
	Check "step executes one instruction (INC `$00 -> `$C022)" ($stp.pc -eq "0xC022") "(got $($stp.pc))"
	Invoke-Tool "remove_breakpoint" @{ id = -1 } | Out-Null
	$brk = Get-Json (Invoke-Tool "run_until_break" @{ timeout_ms = 500 })
	Check "run_until_break times out without breakpoints" ($brk.stopped_by -eq "timeout")
	$r = Invoke-Tool "set_breakpoint" @{ address = '$C020'; type = "q" }
	Check "set_breakpoint rejects an invalid type" ($r.result.isError -eq $true)
	Invoke-Tool "remove_breakpoint" @{ id = -1 } | Out-Null

	# audio / video recording (works headless; audio length follows emulated time, not wall-clock time)
	$wav = Join-Path $work "rec.wav"; $avi = Join-Path $work "rec.avi"
	$r = Invoke-Tool "record_audio_stop"
	Check "record_audio_stop without a recording is an error" ($r.result.isError -eq $true)
	$r = Invoke-Tool "record_video_start" @{ path = $avi; codec = "bogus" }
	Check "record_video_start rejects an unknown codec" ($r.result.isError -eq $true)
	$rec = Get-Json (Invoke-Tool "record_audio_start" @{ path = $wav })
	Check "record_audio_start reports recording" ($rec.recording -eq $true)
	$r = Invoke-Tool "record_audio_start" @{ path = $wav }
	Check "starting audio recording twice is an error" ($r.result.isError -eq $true)
	Invoke-Tool "record_video_start" @{ path = $avi } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 60 } | Out-Null
	Invoke-Tool "record_audio_stop" | Out-Null
	Invoke-Tool "record_video_stop" | Out-Null
	$wb = [IO.File]::ReadAllBytes($wav)
	$secs = ($wb.Length - 44) / ([BitConverter]::ToInt32($wb, 24) * [BitConverter]::ToInt16($wb, 22) * [BitConverter]::ToInt16($wb, 34) / 8)
	Check "WAV has the emulated duration (60 frames ~ 1s)" ($secs -gt 0.95 -and $secs -lt 1.05 -and [Text.Encoding]::ASCII.GetString($wb, 0, 4) -eq "RIFF") "(got $secs s)"
	$ab = [IO.File]::ReadAllBytes($avi)
	Check "AVI is a valid file with 60 frames" ([Text.Encoding]::ASCII.GetString($ab, 8, 3) -eq "AVI" -and [BitConverter]::ToInt32($ab, 48) -eq 60) "(frames=$([BitConverter]::ToInt32($ab, 48)))"

	Check "get_trace rejects rows=0" ($r.result.isError -eq $true)
	$r = Invoke-Tool "get_access_counts" @{ type = "NesInternalRam"; kind = "bogus" }
	Check "get_access_counts rejects an unknown kind" ($r.result.isError -eq $true)
	$r = Invoke-Tool "get_access_counts" @{ type = "NesInternalRam"; address = 5000 }
	Check "get_access_counts rejects an out-of-range address" ($r.result.isError -eq $true)
	Invoke-Tool "reset_access_counts" | Out-Null
	Invoke-Tool "trace_start" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 3 } | Out-Null
	Invoke-Tool "trace_stop" | Out-Null
	$tr = Get-Json (Invoke-Tool "get_trace" @{ rows = 2000 })
	Check "trace recorded instructions" ($tr.returned -gt 3 -and $tr.lines[0].text.Length -gt 0) "(returned=$($tr.returned))"
	$cnt = Get-Json (Invoke-Tool "get_access_counts" @{ type = "NesInternalRam"; kind = "write"; limit = 5 })
	Check "RAM[0] (frame counter) is written every frame" (@($cnt.entries | Where-Object { $_.address -eq "0x0" -and $_.count -ge 3 }).Count -eq 1) ($cnt | ConvertTo-Json -Depth 5 -Compress)
	$ex = Get-Json (Invoke-Tool "get_access_counts" @{ type = "NesPrgRom"; kind = "exec"; limit = 3 })
	Check "exec counters report executed PRG addresses" ($ex.total_addresses -gt 0)
	Invoke-Tool "trace_start" @{ condition = "PC == 0xC020" } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 2 } | Out-Null
	Invoke-Tool "trace_stop" | Out-Null
	$tr = Get-Json (Invoke-Tool "get_trace" @{ rows = 50 })
	Check "trace condition filters rows" ($tr.returned -ge 1 -and @($tr.lines | Where-Object { $_.pc -ne '0xC020' }).Count -eq 0) "(returned=$($tr.returned))"

	# labels
	$lb = Get-Json (Invoke-Tool "set_label" @{ name = "nmi_handler"; address = '$C020'; comment = "frame counter" })
	Check "set_label labels a CPU address" ($lb.name -eq "nmi_handler" -and $lb.cpu_address -eq "0xC020") ("(got " + ($lb | ConvertTo-Json -Compress) + ")")
	$ev = Get-Json (Invoke-Tool "evaluate" @{ expression = "nmi_handler" })
	Check 'label is usable in expressions (PRG is mirrored: $8020 or $C020)' ($ev.value -eq 0xC020 -or $ev.value -eq 0x8020) "(got $($ev.value))"
	$lbs = Get-Json (Invoke-Tool "get_labels")
	Check "get_labels lists it with its comment" (@($lbs.labels | Where-Object { $_.name -eq "nmi_handler" -and $_.comment -eq "frame counter" }).Count -eq 1)
	$r = Invoke-Tool "set_label" @{ name = "1bad name"; address = '$C020' }
	Check "set_label rejects an invalid name" ($r.result.isError -eq $true)
	$r = Invoke-Tool "set_label" @{ name = "unmapped"; address = '$2000' }
	Check "set_label rejects an unmapped CPU address" ($r.result.isError -eq $true)
	$lb = Get-Json (Invoke-Tool "set_label" @{ name = "ram_counter"; address = 0; memory_type = "NesInternalRam" })
	Check "set_label accepts a raw memory_type address" ($lb.memory_type -eq "NesInternalRam")
	Invoke-Tool "delete_label" @{ name = "nmi_handler" } | Out-Null
	$lbs = Get-Json (Invoke-Tool "get_labels")
	Check "delete_label removes it" (@($lbs.labels | Where-Object { $_.name -eq "nmi_handler" }).Count -eq 0 -and @($lbs.labels).Count -eq 1)
	$r = Invoke-Tool "delete_label" @{ name = "nmi_handler" }
	Check "delete_label on an unknown name is an error" ($r.result.isError -eq $true)
	$d = Get-Json (Invoke-Tool "delete_label" @{ all = $true })
	Check "delete_label all clears everything" ($d.deleted -eq 1 -and (Get-Json (Invoke-Tool "get_labels")).count -eq 0)

	# lua
	$lua = Get-Json (Invoke-Tool "run_lua" @{ code = "emu.log('hello from lua ' .. (1+2))" })
	Check "run_lua returns the script log" ($lua.log -like "*hello from lua 3*") "(got $($lua.log))"
	Check "run_lua unloads one-shot scripts" ($null -eq $lua.script_id)
	$lua = Get-Json (Invoke-Tool "run_lua" @{ code = "emu.log('byte0=' .. emu.read(0x10, emu.memType.nesInternalRam))" })
	Check "lua can read emulator memory" ($lua.log -like "*byte0=222*") "(got $($lua.log))"
	$k = Get-Json (Invoke-Tool "run_lua" @{ code = "n=0; emu.addEventCallback(function() n=n+1; emu.log('frame '..n) end, emu.eventType.endFrame)"; keep = $true })
	Check "run_lua keep=true returns a script id" ($k.script_id -ge 0)
	Invoke-Tool "run_frames" @{ frames = 3 } | Out-Null
	$sl = Get-Json (Invoke-Tool "get_script_log" @{ script_id = $k.script_id })
	Check "kept script callbacks fire during run_frames" ($sl.log -like "*frame 3*") "(got $($sl.log))"
	$r = Invoke-Tool "remove_script" @{ script_id = $k.script_id }
	Check "remove_script succeeds" ($r.result.isError -ne $true)
	$r = Invoke-Tool "run_lua" @{ code = "   " }
	Check "run_lua rejects empty code" ($r.result.isError -eq $true)
	$st = Get-Json (Invoke-Tool "get_status")
	Check "emulator is paused after lua tools" ($st.paused -eq $true)

	# save state / load state restores the frame counter and memory
	$statePath = Join-Path $work "state.mss"
	Invoke-Tool "save_state" @{ path = $statePath } | Out-Null
	Check "save_state wrote a file" (Test-Path $statePath)
	$saved = (Get-Json (Invoke-Tool "get_status")).frame_count
	Invoke-Tool "run_frames" @{ frames = 30 } | Out-Null
	Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = 0x10; hex = "00" } | Out-Null
	$st = Get-Json (Invoke-Tool "load_state" @{ path = $statePath })
	Check "load_state restores the frame counter" ($st.frame_count -eq $saved) "(saved $saved, got $($st.frame_count))"
	$mem = Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0x10; length = 1 })
	Check "load_state restores memory" ($mem.hex -eq "DE") "(got $($mem.hex))"

	# screenshot (needs at least one rendered frame)
	$r = Invoke-Tool "screenshot"
	$img = $r.result.content | Where-Object { $_.type -eq "image" }
	Check "screenshot returns a PNG image" ($null -ne $img -and $img.mimeType -eq "image/png")
	if ($img) {
		$bytes = [Convert]::FromBase64String($img.data)
		Check "screenshot data has the PNG signature" ($bytes[1] -eq 0x50 -and $bytes[2] -eq 0x4E -and $bytes[3] -eq 0x47)
	}

	# input
	$r = Invoke-Tool "set_input" @{ buttons = @("a", "start"); frames = 2 }
	Check "set_input accepts buttons" ($r.result.isError -ne $true)
	$r = Invoke-Tool "set_input" @{ buttons = @("banana"); frames = 1 }
	Check "set_input rejects unknown buttons" ($r.result.isError -eq $true)
	# the input provider also works while the debugger runs (pad.nes copies button A of controller 1 to RAM[1])
	Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
	Invoke-Tool "set_input" @{ buttons = @("a"); frames = 3 } | Out-Null
	$a = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 1 })).hex
	Invoke-Tool "run_frames" @{ frames = 2 } | Out-Null
	$released = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 1 })).hex
	Check "set_input presses A with the debugger running, released afterwards" ($a -eq "01" -and $released -eq "00") "(held=$a released=$released)"
	Invoke-Tool "load_rom" @{ path = $rom } | Out-Null

	# reset puts the frame counter back
	$st = Get-Json (Invoke-Tool "reset")
	Check "reset restarts frame counting" ($st.frame_count -le 2) "(got $($st.frame_count))"
	# movies + cheats
	$mmo = Join-Path $work "t.mmo"
	$r = Invoke-Tool "movie_stop"
	Check "movie_stop without a movie is an error" ($r.result.isError -eq $true)
	$r = Invoke-Tool "movie_play" @{ path = (Join-Path $work "nope.mmo") }
	Check "movie_play with a missing file is an error" ($r.result.isError -eq $true)
	$r = Invoke-Tool "movie_record" @{ path = $mmo; from = "bogus" }
	Check "movie_record rejects an unknown 'from'" ($r.result.isError -eq $true)
	$mv = Get-Json (Invoke-Tool "movie_record" @{ path = $mmo; from = "power_on" })
	Check "movie_record starts recording" ($mv.recording -eq $true)
	$r = Invoke-Tool "movie_play" @{ path = $mmo }
	Check "movie_play while recording is an error" ($r.result.isError -eq $true)
	Invoke-Tool "run_frames" @{ frames = 30 } | Out-Null
	Invoke-Tool "movie_stop" | Out-Null
	Check "movie file was written" ((Test-Path $mmo) -and (Get-Item $mmo).Length -gt 0)
	$ram1 = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0; length = 1 })).hex
	Invoke-Tool "load_rom" @{ path = $rom } | Out-Null
	$mv = Get-Json (Invoke-Tool "movie_play" @{ path = $mmo })
	Check "movie_play starts playback" ($mv.playing -eq $true)
	Invoke-Tool "run_frames" @{ frames = 30 } | Out-Null
	$ram2 = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0; length = 1 })).hex
	Check "replay reproduces the recorded state" ($ram1 -eq $ram2) "($ram1 vs $ram2)"
	Invoke-Tool "movie_stop" | Out-Null
	$r = Invoke-Tool "set_cheats" @{ codes = @("ZZZZ") }
	Check "set_cheats rejects an invalid code" ($r.result.isError -eq $true)
	$ch = Get-Json (Invoke-Tool "set_cheats" @{ codes = @("SXIOPO", "NesGameGenie:GOSSIP") })
	Check "set_cheats accepts valid codes" ($ch.cheats.Count -eq 2)
	$ch = Get-Json (Invoke-Tool "set_cheats" @{ codes = @() })
	Check "set_cheats with an empty list clears cheats" ((Get-Json (Invoke-Tool "get_cheats")).cheats.Count -eq 0)
	# breakpoints survive load_rom
	Invoke-Tool "set_breakpoint" @{ address = '$C020'; type = "x" } | Out-Null
	Invoke-Tool "load_rom" @{ path = $rom } | Out-Null
	$bk = Get-Json (Invoke-Tool "run_until_break" @{ timeout_ms = 5000 })
	Check "breakpoint still fires after load_rom" ($bk.stopped_by -eq "Breakpoint" -and $bk.pc -eq "0xC020") ($bk | ConvertTo-Json -Compress)
	Invoke-Tool "remove_breakpoint" @{ id = -1 } | Out-Null
	# PPU viewers
	$pal = Get-Json (Invoke-Tool "get_palette")
	Check "get_palette returns 32 NES colors" ($pal.color_count -eq 32 -and $pal.colors.Count -eq 32 -and $pal.colors[0] -match '^#[0-9A-F]{6}$')
	$spr = Get-Json (Invoke-Tool "get_sprites")
	Check "get_sprites reports 64 NES sprites" ($spr.sprite_count -eq 64)
	$r = Invoke-Tool "get_sprites" @{ image = $true; visible_only = $false }
	$img = @($r.result.content | Where-Object { $_.type -eq "image" })
	Check "get_sprites image=true returns a PNG" ($img.Count -eq 1 -and ([Convert]::FromBase64String($img[0].data)[1..3] -join ',') -eq '80,78,71')
	$r = Invoke-Tool "get_tilemap" @{ layer = 0 }
	$img = @($r.result.content | Where-Object { $_.type -eq "image" })
	$info = $r.result.content[0].text | ConvertFrom-Json
	Check "get_tilemap returns the 512x480 NES map as PNG" ($img.Count -eq 1 -and $info.width -eq 512 -and $info.height -eq 480 -and ([Convert]::FromBase64String($img[0].data)[1..3] -join ',') -eq '80,78,71')
	$r = Invoke-Tool "get_tilemap" @{ layer = 9 }
	Check "get_tilemap on a missing layer lists the available ones" ($r.result.isError -eq $true -and $r.result.content[0].text -like "*Available layers: 0*")
	$r = Invoke-Tool "get_tilemap" @{ layer = 99 }
	Check "get_tilemap rejects an out-of-range layer" ($r.result.isError -eq $true)
	# screen as text / hash
	$tx = Get-Json (Invoke-Tool "get_screen_text")
	Check "get_screen_text returns the visible 32x30 NES tile grid" ($tx.columns -eq 32 -and $tx.rows -eq 30 -and @($tx.tiles).Count -eq 30 -and @($tx.tiles[0] -split ' ').Count -eq 32) ($tx | ConvertTo-Json -Compress -Depth 3).Substring(0, 200)
	Check "get_screen_text lists the sprites by default" ($null -ne $tx.sprites)
	$tbl = Join-Path $work "t.tbl"; Set-Content $tbl "00= `n01=A"
	$tx = Get-Json (Invoke-Tool "get_screen_text" @{ tbl_path = $tbl; sprites = $false })
	Check "get_screen_text with a .tbl adds translated rows (blank screen = spaces, sprites omitted)" (@($tx.text).Count -eq 30 -and $tx.text[0].Length -eq 32 -and $null -eq $tx.sprites)
	$r = Invoke-Tool "get_screen_text" @{ tbl_path = (Join-Path $work "nope.tbl") }
	Check "get_screen_text rejects a missing .tbl file" ($r.result.isError -eq $true)
	$r = Invoke-Tool "get_screen_text" @{ layer = 99 }
	Check "get_screen_text rejects an out-of-range layer" ($r.result.isError -eq $true)
	$h1 = Get-Json (Invoke-Tool "get_screen_hash"); $h2 = Get-Json (Invoke-Tool "get_screen_hash")
	Check "get_screen_hash is stable while nothing runs" ($h1.hash -match '^[0-9A-F]{16}$' -and $h1.hash -eq $h2.hash)
	Invoke-Tool "write_memory" @{ type = "NesPaletteRam"; address = 0; hex = "16" } | Out-Null
	Invoke-Tool "run_frames" @{ frames = 2 } | Out-Null
	$h3 = Get-Json (Invoke-Tool "get_screen_hash")
	Check "get_screen_hash changes when the picture changes" ($h3.hash -ne $h1.hash)

	# labels: export/import round trip, reset by load_rom
	Invoke-Tool "set_label" @{ name = "lab_a"; address = '$C020'; comment = "round trip" } | Out-Null
	Invoke-Tool "set_label" @{ name = "lab_ram"; address = 5; memory_type = "NesInternalRam" } | Out-Null
	$mlb = Join-Path $work "labels.mlb"
	$ex = Get-Json (Invoke-Tool "export_labels" @{ path = $mlb })
	Check "export_labels writes the .mlb file" ($ex.exported -eq 2 -and (Test-Path $mlb) -and ((Get-Content $mlb -Raw) -match "lab_a"))
	Invoke-Tool "delete_label" @{ all = $true } | Out-Null
	$im = Get-Json (Invoke-Tool "import_labels" @{ path = $mlb })
	$lbs = Get-Json (Invoke-Tool "get_labels")
	Check "import_labels restores the exported labels" ($im.parse_errors -eq 0 -and $lbs.count -eq 2 -and @($lbs.labels | Where-Object { $_.name -eq "lab_a" -and $_.comment -eq "round trip" }).Count -eq 1) ($lbs | ConvertTo-Json -Compress)
	$r = Invoke-Tool "import_labels" @{ path = (Join-Path $work "nope.mlb") }
	Check "import_labels on a missing file is an error" ($r.result.isError -eq $true)
	$bad = Join-Path $work "bad.mlb"; Set-Content $bad "this is not a label row"
	$im = Get-Json (Invoke-Tool "import_labels" @{ path = $bad })
	Check "import_labels counts unparsable rows" ($im.parse_errors -eq 1)
	# symbol files of assemblers
	$fns = Join-Path $work "game.fns"; Set-Content $fns 'fns_lab = $C020'
	$im = Get-Json (Invoke-Tool "import_labels" @{ path = $fns })
	Check "import_labels reads a NESASM .fns symbol file" ($im.format -eq "fns" -and $im.labels_now -gt $im.labels_before -and $null -ne (Get-Json (Invoke-Tool "get_labels")).labels.Where({ $_.name -eq "fns_lab" })[0]) ($im | ConvertTo-Json -Compress)
	$odd = Join-Path $work "labels.txt"; Set-Content $odd "x"
	$r = Invoke-Tool "import_labels" @{ path = $odd }
	Check "import_labels rejects an unsupported file type" ($r.result.isError -eq $true)
	$r = Invoke-Tool "import_labels" @{ path = (Join-Path $work "nope.dbg") }
	Check "import_labels on a missing .dbg file is an error" ($r.result.isError -eq $true)
	Invoke-Tool "load_rom" @{ path = $rom } | Out-Null
	Check "load_rom drops the labels of the previous game" ((Get-Json (Invoke-Tool "get_labels")).count -eq 0)

	# regression: label changes must not wipe MCP breakpoints (LabelManager rewrites the core breakpoint list)
	Invoke-Tool "set_breakpoint" @{ address = '$C020' } | Out-Null
	Invoke-Tool "set_label" @{ name = "bp_lab"; address = '$C030' } | Out-Null
	Invoke-Tool "reset" | Out-Null
	$bk = Get-Json (Invoke-Tool "run_until_break" @{ timeout_ms = 5000 })
	Check "breakpoint survives set_label" ($bk.stopped_by -eq "Breakpoint" -and $bk.pc -eq "0xC020") ($bk | ConvertTo-Json -Compress)
	Invoke-Tool "remove_breakpoint" @{ id = -1 } | Out-Null
	Invoke-Tool "delete_label" @{ all = $true } | Out-Null

	# regression (headless): an assert(...) label comment threw NullReferenceException (no main window)
	$r = Invoke-Tool "set_label" @{ name = "assert_lab"; address = '$C020'; comment = 'assert(a == $12)' }
	Check "set_label accepts an assert(...) comment" ($r.result.isError -ne $true) (Get-Text $r)
	# regression: MCP breakpoints replace the core list; the label asserts must be sent along (A is $80 in the NMI)
	Invoke-Tool "set_breakpoint" @{ address = '$C040' } | Out-Null
	Invoke-Tool "reset" | Out-Null
	$bk = Get-Json (Invoke-Tool "run_until_break" @{ timeout_ms = 5000 })
	Check "label assert fires while an MCP breakpoint exists" ($bk.stopped_by -eq "Breakpoint" -and $bk.pc -eq "0xC020") ($bk | ConvertTo-Json -Compress)
	# regression: the stop was reported as breakpoint_id 1000000 (the core's id) instead of as an assert
	Check "run_until_break reports the assert, not a breakpoint id" ($bk.assert -eq $true -and $bk.condition -eq 'a == $12' -and $null -eq $bk.breakpoint_id) ($bk | ConvertTo-Json -Compress)
	Invoke-Tool "remove_breakpoint" @{ id = -1 } | Out-Null
	Invoke-Tool "delete_label" @{ all = $true } | Out-Null

	# profiler / CDL / save_rom
	Invoke-Tool "reset_profiler" | Out-Null
	Invoke-Tool "reset_cdl" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 5 } | Out-Null
	$pf = Get-Json (Invoke-Tool "get_profile" @{ limit = 5; sort = "calls" })
	Check "get_profile lists functions (NMI handler) with cycles" ($pf.function_count -ge 1 -and $pf.functions[0].calls -ge 1 -and $pf.functions[0].inclusive_cycles -gt 0) ($pf | ConvertTo-Json -Compress -Depth 5)
	$r = Invoke-Tool "get_profile" @{ sort = "bogus" }
	Check "get_profile rejects a bad sort" ($r.result.isError -eq $true)
	$r = Invoke-Tool "get_profile" @{ limit = 0 }
	Check "get_profile rejects limit 0" ($r.result.isError -eq $true)
	$cs = Get-Json (Invoke-Tool "get_cdl_stats")
	Check "get_cdl_stats sees executed code" ($cs.total_bytes -gt 0 -and $cs.code_bytes -gt 0) ($cs | ConvertTo-Json -Compress)
	$cdl = Join-Path $work "t.cdl"
	$sv = Get-Json (Invoke-Tool "save_cdl" @{ path = $cdl })
	Check "save_cdl writes a file" ($sv.size -gt 0 -and (Test-Path $cdl))
	Invoke-Tool "reset_cdl" | Out-Null
	Check "reset_cdl clears code bytes" ((Get-Json (Invoke-Tool "get_cdl_stats")).code_bytes -eq 0)
	$ld = Get-Json (Invoke-Tool "load_cdl" @{ path = $cdl })
	Check "load_cdl restores code bytes" ($ld.code_bytes -eq $cs.code_bytes) ($ld | ConvertTo-Json -Compress)
	$r = Invoke-Tool "load_cdl" @{ path = (Join-Path $work "nope.cdl") }
	Check "load_cdl on a missing file is an error" ($r.result.isError -eq $true)
	$out = Join-Path $work "out.nes"
	$sr = Get-Json (Invoke-Tool "save_rom" @{ path = $out })
	Check "save_rom writes the ROM" ($sr.size -eq (Get-Item $rom).Length -and (Test-Path $out))
	$r = Invoke-Tool "save_rom" @{ path = $out; strip = "bogus" }
	Check "save_rom rejects a bad strip option" ($r.result.isError -eq $true)

	# event viewer (the test ROM writes $2000 once right after reset)
	Invoke-Tool "reset" | Out-Null
	Invoke-Tool "run_frames" @{ frames = 1 } | Out-Null
	$ev = Get-Json (Invoke-Tool "get_events" @{ limit = 50; include_previous_frame = $true })
	Check "get_events returns the $2000 write with scanline/cycle/register" (@($ev.events | Where-Object { $_.address -eq "0x2000" -and $_.operation -eq "Write" -and $_.value -eq 128 }).Count -ge 1) ($ev | ConvertTo-Json -Compress -Depth 5)
	$ev = Get-Json (Invoke-Tool "get_events" @{ type = "Nmi" })
	Check "get_events type filter only returns that type" (@($ev.events | Where-Object { $_.type -ne "Nmi" }).Count -eq 0)
	$r = Invoke-Tool "get_events" @{ type = "Bogus" }
	Check "get_events rejects an unknown type" ($r.result.isError -eq $true)
	$r = Invoke-Tool "get_events" @{ limit = 0 }
	Check "get_events rejects limit 0" ($r.result.isError -eq $true)



	# trace + memory access counters
	$r = Invoke-Tool "get_trace" @{ rows = 0 }

	Test-ReverseTools
	Test-DocsLuaExamples
}

# ---- agent knowledge base (docs/agents, embedded in the executable) ---------------------------------------
$docsDir = (Resolve-Path (Join-Path $PSScriptRoot "..\..\docs\agents")).Path

function Test-DocsWithoutRom {
	Write-Host "[agent docs]"
	$res = (Invoke-Mcp "resources/list").result.resources.uri
	Check "resources/list offers mesen://docs and the Lua reference page" (($res -contains "mesen://docs") -and ($res -contains "mesen://docs/reference/lua-api.md") -and ($res -contains "mesen://docs/consoles/nes.md")) (($res | Where-Object { $_ -like "mesen://docs*" }) -join ",")
	$idx = (Invoke-Mcp "resources/read" @{ uri = "mesen://docs" }).result.contents[0]
	Check "resources/read mesen://docs returns the README and the page list" ($idx.mimeType -eq "text/markdown" -and $idx.text -like "*knowledge base*" -and $idx.text -like "*mesen://docs/recipes.md*")
	$pg = (Invoke-Mcp "resources/read" @{ uri = "mesen://docs/expressions.md" }).result.contents[0]
	Check "resources/read of a docs page returns it" ($pg.text -like "*Debugger expressions*")

	$r = Invoke-Tool "search_docs" @{ query = "addMemoryCallback" }
	$hits = @((Get-Json $r).results)
	Check "search_docs works without a ROM and ranks the function section first" ($hits.Count -ge 1 -and $hits[0].path -eq "reference/lua-api.md" -and $hits[0].section -eq "emu.addMemoryCallback") ($hits | ConvertTo-Json -Compress -Depth 3)
	$hits = @((Get-Json (Invoke-Tool "search_docs" @{ query = "nes ppu registers"; max_results = 2 })).results)
	Check "search_docs honours max_results" ($hits.Count -le 2 -and $hits.Count -ge 1)
	Check "search_docs without query is an error" ((Invoke-Tool "search_docs" @{}).result.isError -eq $true)
	Check "search_docs with a blank query is an error" ((Invoke-Tool "search_docs" @{ query = "  " }).result.isError -eq $true)
	$none = Get-Json (Invoke-Tool "search_docs" @{ query = "zzqqxxnothing" })
	Check "search_docs with no match returns an empty list" (@($none.results).Count -eq 0)

	$all = Get-Json (Invoke-Tool "read_doc" @{})
	Check "read_doc without path lists the pages" (@($all.pages) -contains "README.md" -and @($all.pages) -contains "reference/mcp-tools.md" -and @($all.pages).Count -ge 14)
	$readme = Get-Text (Invoke-Tool "read_doc" @{ path = "README.md" })
	Check "read_doc returns a page" ($readme -like "*Ten rules*")
	$sec = Get-Text (Invoke-Tool "read_doc" @{ path = "reference/lua-api.md"; section = "emu.read" })
	Check "read_doc with section returns only that section" ($sec -like "### emu.read*" -and $sec -like "*memoryType*" -and $sec -notlike "*### emu.write*")
	Check "read_doc of an unknown page is an error" ((Invoke-Tool "read_doc" @{ path = "nope.md" }).result.isError -eq $true)
	Check "read_doc of an unknown section is an error" ((Invoke-Tool "read_doc" @{ path = "README.md"; section = "no such heading" }).result.isError -eq $true)
	Check "read_doc finds a page by its short path suggestion" ((Get-Text (Invoke-Tool "read_doc" @{ path = "lua-api.md" })) -like "*Did you mean 'reference/lua-api.md'*")
	Check "resources/read of an unknown docs page is an error" ($null -ne (Invoke-Mcp "resources/read" @{ uri = "mesen://docs/nope.md" }).error)

	# the embedded pages are the files of the repository
	$fileReadme = [IO.File]::ReadAllText((Join-Path $docsDir "README.md")).Replace("`r`n", "`n")
	Check "embedded README equals docs/agents/README.md" ($readme.Replace("`r`n", "`n").TrimEnd() -eq $fileReadme.TrimEnd())
}

# Every ```lua block that starts with "-- test:nes" in the handwritten pages must run without a Lua error on the test ROM
function Test-DocsLuaExamples {
	$blocks = @()
	foreach ($page in "lua-guide.md", "recipes.md", "expressions.md") {
		$text = [IO.File]::ReadAllText((Join-Path $docsDir $page)).Replace("`r`n", "`n")
		foreach ($m in [regex]::Matches($text, '(?s)```lua\n(-- test:nes\n.*?)```')) { $blocks += ,@($page, $m.Groups[1].Value) }
	}
	Check "docs contain runnable Lua examples" ($blocks.Count -ge 6) ("found " + $blocks.Count)
	$i = 0
	foreach ($b in $blocks) {
		$i++
		$log = (Get-Json (Invoke-Tool "run_lua" @{ code = $b[1]; name = "doc$i" })).log
		Check "docs Lua example $i of $($b[0]) runs without error" ($log -like "*Script loaded successfully.*") $log
	}
}

function Test-ReverseTools {
	Write-Host "[search_bytes / snapshots / capture_every]"
	Invoke-Tool "load_rom" @{ path = $rom } | Out-Null
	Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$100'; hex = "A9 42 8D 00 20 4D 45 53 45 4E" } | Out-Null

	$r = Get-Json (Invoke-Tool "search_bytes" @{ type = "NesInternalRam"; pattern = "A9 42 8D" })
	Check "search_bytes finds written bytes with their address and context" ($r.count -eq 1 -and $r.matches[0].address -eq "0x100" -and $r.matches[0].context -like "*A9 42 8D 00 20*") ($r | ConvertTo-Json -Compress -Depth 5)
	$r = Get-Json (Invoke-Tool "search_bytes" @{ type = "NesInternalRam"; pattern = "A9 ?? 8D ?? 20" })
	Check "search_bytes wildcards match any byte" ($r.count -eq 1 -and $r.matches[0].address -eq "0x100")
	$r = Get-Json (Invoke-Tool "search_bytes" @{ type = "NesInternalRam"; text = "MESEN" })
	Check "search_bytes finds ASCII text" ($r.count -eq 1 -and $r.matches[0].address -eq "0x105")
	$r = Get-Json (Invoke-Tool "search_bytes" @{ type = "NesInternalRam"; pattern = "00"; max_results = 5 })
	Check "search_bytes max_results truncates" ($r.count -eq 5 -and $r.truncated -eq $true)
	$r = Get-Json (Invoke-Tool "search_bytes" @{ type = "NesInternalRam"; pattern = "A9 42 8D"; start = 0x200 })
	Check "search_bytes respects start" ($r.count -eq 0)
	$r = Get-Json (Invoke-Tool "search_bytes" @{ type = "NesMemory"; pattern = "4D 45 53 45 4E"; start = 0; length = 0x800 })
	Check "search_bytes works on a CPU address space (RAM part)" ($r.count -ge 1)
	foreach ($bad in @(@{ pattern = "ZZ" }, @{ pattern = "?? ??" }, @{}, @{ pattern = "AA"; text = "A" })) {
		$args2 = @{ type = "NesInternalRam" } + $bad
		Check "search_bytes rejects bad arguments ($($bad.Keys -join ','))" ((Invoke-Tool "search_bytes" $args2).result.isError -eq $true)
	}
	Check "search_bytes rejects an unknown memory type" ((Invoke-Tool "search_bytes" @{ type = "Nope"; pattern = "AA" }).result.isError -eq $true)

	# snapshots
	Invoke-Tool "memory_snapshot" @{ name = "before"; type = "NesInternalRam"; start = 0x100; length = 16 } | Out-Null
	Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$102'; hex = "FF" } | Out-Null
	Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$10A'; hex = "11 22" } | Out-Null
	$d = Get-Json (Invoke-Tool "memory_diff" @{ name = "before" })
	Check "memory_diff lists exactly the changed ranges" ($d.changed_bytes -eq 3 -and @($d.ranges).Count -eq 2 -and $d.ranges[0].address -eq "0x102" -and $d.ranges[0].new -eq "FF" -and $d.ranges[1].address -eq "0x10A" -and $d.ranges[1].length -eq 2) ($d | ConvertTo-Json -Compress -Depth 5)
	Invoke-Tool "memory_snapshot" @{ name = "after"; type = "NesInternalRam"; start = 0x100; length = 16 } | Out-Null
	$d = Get-Json (Invoke-Tool "memory_diff" @{ name = "before"; against = "after" })
	Check "memory_diff can compare two snapshots" ($d.changed_bytes -eq 3)
	$d = Get-Json (Invoke-Tool "memory_diff" @{ name = "after" })
	Check "memory_diff of an unchanged snapshot is empty" ($d.changed_bytes -eq 0 -and @($d.ranges).Count -eq 0)
	$l = Get-Json (Invoke-Tool "list_snapshots")
	Check "list_snapshots lists both" (@($l.snapshots).Count -eq 2)
	Check "memory_diff with an unknown snapshot is an error" ((Invoke-Tool "memory_diff" @{ name = "nope" }).result.isError -eq $true)
	Check "memory_snapshot rejects a bad name" ((Invoke-Tool "memory_snapshot" @{ name = "a b"; type = "NesInternalRam" }).result.isError -eq $true)
	Check "delete_snapshot removes it" ((Invoke-Tool "delete_snapshot" @{ name = "after" }).result.isError -ne $true -and @((Get-Json (Invoke-Tool "list_snapshots")).snapshots).Count -eq 1)
	Check "delete_snapshot of an unknown name is an error" ((Invoke-Tool "delete_snapshot" @{ name = "after" }).result.isError -eq $true)
	Invoke-Tool "load_rom" @{ path = $rom } | Out-Null
	Check "load_rom clears the snapshots" (@((Get-Json (Invoke-Tool "list_snapshots")).snapshots).Count -eq 0)

	# run_frames with capture_every: one grid image, paused, frame count advanced
	$f0 = (Get-Json (Invoke-Tool "get_status")).frame_count
	$r = Invoke-Tool "run_frames" @{ frames = 40; capture_every = 10 }
	$imgs = @($r.result.content | Where-Object { $_.type -eq "image" })
	$st = Get-Json $r
	Check "run_frames capture_every returns one image" ($imgs.Count -eq 1 -and $imgs[0].mimeType -eq "image/png")
	Check "run_frames capture_every runs all frames, lists them and leaves the emulator paused" (($st.frame_count - $f0) -eq 40 -and $st.paused -eq $true -and @($st.captured_frames).Count -eq 4) ($st | ConvertTo-Json -Compress -Depth 4)
	$small = [Convert]::FromBase64String($imgs[0].data)
	$r2 = Invoke-Tool "run_frames" @{ frames = 40; capture_every = 10; scale = 1 }
	$big = [Convert]::FromBase64String((@($r2.result.content | Where-Object { $_.type -eq "image" })[0]).data)
	Check "capture_every scale changes the grid size" ($big.Length -gt $small.Length)
	Check "capture_every with too many screenshots is an error" ((Invoke-Tool "run_frames" @{ frames = 100; capture_every = 1 }).result.isError -eq $true)
	Check "capture_every 0 is an error" ((Invoke-Tool "run_frames" @{ frames = 10; capture_every = 0 }).result.isError -eq $true)
	$r = Invoke-Tool "run_frames" @{ frames = 5 }
	Check "run_frames without capture_every returns no image" (@($r.result.content | Where-Object { $_.type -eq "image" }).Count -eq 0)

	$tl = (Invoke-Mcp "tools/list").result.tools
	$ann = { param($n) ($tl | Where-Object { $_.name -eq $n }).annotations }
	Check "new tools carry annotations" ((& $ann "search_bytes").readOnlyHint -eq $true -and (& $ann "memory_diff").readOnlyHint -eq $true -and (& $ann "list_snapshots").readOnlyHint -eq $true -and (& $ann "delete_snapshot").destructiveHint -eq $true)
}

# Smaller scenario for consoles other than NES: console detection, registers, stepping, breakpoints, states, reset.
function Test-ConsoleSmoke([string]$label, [string]$path, [string]$console, [string]$memType, [string[]]$regs, [string]$loopPc) {
	Write-Host "[$label]"
	$st = Get-Json (Invoke-Tool "load_rom" @{ path = $path })
	Check "$label detected as $console" ($st.rom_loaded -eq $true -and $st.console -eq $console) "(got $($st.console))"
	Check "$label paused after load_rom" ($st.paused -eq $true)

	$before = $st.frame_count
	$st = Get-Json (Invoke-Tool "run_frames" @{ frames = 5 })
	Check "$label run_frames advances exactly 5 frames" (($st.frame_count - $before) -eq 5) "(got $($st.frame_count - $before))"
	Check "$label paused after run_frames" ($st.paused -eq $true)

	$types = (Get-Json (Invoke-Tool "list_memory_types")).memory_types.type
	Check "$label lists memory type $memType" ($types -contains $memType)
	$cpu = Get-Json (Invoke-Tool "get_cpu_state")
	foreach ($r in $regs) { Check "$label get_cpu_state has register $r" ($null -ne $cpu.registers.$r) }

	$pc = (Get-Json (Invoke-Tool "get_pc")).hex
	$dis = Get-Json (Invoke-Tool "disassemble" @{ address = $pc; rows = 2 })
	Check "$label disassemble returns text at PC" (@($dis.lines | Where-Object { $_.text }).Count -ge 1)
	$stp = Get-Json (Invoke-Tool "step" @{ count = 1 })
	Check "$label step reports a stop" ($stp.stopped_by -eq "CpuStep")

	$bp = Get-Json (Invoke-Tool "set_breakpoint" @{ address = $loopPc })
	$brk = Get-Json (Invoke-Tool "run_until_break" @{ timeout_ms = 5000 })
	Check "$label breakpoint at $loopPc hit" ($brk.stopped_by -eq "Breakpoint" -and [Convert]::ToInt32($brk.pc, 16) -eq [Convert]::ToInt32($loopPc, 16)) "(got $($brk.stopped_by) $($brk.pc))"
	Invoke-Tool "remove_breakpoint" @{ id = -1 } | Out-Null

	$ss = Join-Path $work ("$label.mss")
	Invoke-Tool "save_state" @{ path = $ss } | Out-Null
	$saved = (Get-Json (Invoke-Tool "get_status")).frame_count
	Invoke-Tool "run_frames" @{ frames = 10 } | Out-Null
	$st = Get-Json (Invoke-Tool "load_state" @{ path = $ss })
	Check "$label load_state restores the frame counter" ($st.frame_count -eq $saved) "(saved $saved, got $($st.frame_count))"

	$img = (Invoke-Tool "screenshot").result.content | Where-Object { $_.type -eq "image" }
	Check "$label screenshot returns an image" ($null -ne $img)
	$st = Get-Json (Invoke-Tool "reset")
	Check "$label paused after reset" ($st.paused -eq $true)
}

# Real ROMs from <repo>\roms (not committed; skipped when missing). Generic checks: no known loop address.
function Test-RomSmoke([string]$label, [string]$file, [string]$console, [string[]]$regs) {
	$path = Join-Path $RomsDir $file
	if (-not (Test-Path -LiteralPath $path)) { Write-Host "  skip $label (no $file)"; return }
	Write-Host "[$label]"
	$st = Get-Json (Invoke-Tool "load_rom" @{ path = $path })
	Check "$label detected as $console" ($st.console -eq $console) "(got $($st.console))"
	Check "$label paused after load_rom" ($st.paused -eq $true)
	$before = $st.frame_count; $st = Get-Json (Invoke-Tool "run_frames" @{ frames = 60 })
	Check "$label run_frames advances exactly 60 frames" (($st.frame_count - $before) -eq 60 -and $st.paused -eq $true) "(from $before to $($st.frame_count))"
	# Regression (no debugger yet): the pause used to land mid-frame, making the frame count off by one
	$bad = 0
	for ($i = 0; $i -lt 12; $i++) {
		$a = (Get-Json (Invoke-Tool "get_status")).frame_count
		$b = (Get-Json (Invoke-Tool "run_frames" @{ frames = 7 })).frame_count
		if (($b - $a) -ne 7) { $bad++ }
	}
	Check "$label run_frames is exact on 12 consecutive calls" ($bad -eq 0) "($bad calls were off)"
	$cpu = Get-Json (Invoke-Tool "get_cpu_state")
	foreach ($r in $regs) { Check "$label register $r" ($null -ne $cpu.registers.$r) }
	$pc = (Get-Json (Invoke-Tool "get_pc")).hex
	$dis = Get-Json (Invoke-Tool "disassemble" @{ address = $pc; rows = 3 })
	Check "$label disassemble at PC" (@($dis.lines | Where-Object { $_.text }).Count -ge 1)
	$stp = Get-Json (Invoke-Tool "step" @{ count = 2 })
	Check "$label step" ($stp.stopped_by -eq "CpuStep")
	Invoke-Tool "set_breakpoint" @{ address = (Get-Json (Invoke-Tool "get_pc")).hex } | Out-Null
	$brk = Get-Json (Invoke-Tool "run_until_break" @{ timeout_ms = 5000 })
	Check "$label breakpoint hit" ($brk.stopped_by -eq "Breakpoint") "(got $($brk.stopped_by))"
	Invoke-Tool "remove_breakpoint" @{ id = -1 } | Out-Null
	$img = (Invoke-Tool "screenshot").result.content | Where-Object { $_.type -eq "image" }
	Check "$label screenshot" ($null -ne $img)
	$st = Get-Json (Invoke-Tool "reset")
	Check "$label paused after reset" ($st.paused -eq $true)
}

function Wait-Port([int]$port, [int]$timeoutMs = 15000) {
	$sw = [Diagnostics.Stopwatch]::StartNew()
	while ($sw.ElapsedMilliseconds -lt $timeoutMs) {
		try { $c = New-Object Net.Sockets.TcpClient; $c.Connect("127.0.0.1", $port); $c.Close(); return $true } catch { Start-Sleep -Milliseconds 200 }
	}
	return $false
}

function Invoke-Http([string]$body, [hashtable]$headers = @{}) {
	return (Invoke-WebRequest -Uri "http://127.0.0.1:$Port/mcp" -Method Post -Body $body -ContentType "application/json" -Headers $headers -UseBasicParsing -TimeoutSec 120)
}

try {
	# ---- HTTP (headless), with token ----------------------------------------------------------------------
	$token = "test-token-123"
	$p = Start-Process -FilePath $Exe -ArgumentList "--mcp-http=$Port", "--mcp-token=$token" -PassThru -WindowStyle Hidden
	try {
		if (-not (Wait-Port $Port)) { throw "MCP HTTP server did not start on port $Port" }

		Write-Host "[http auth]"
		try { Invoke-Http (New-Request "ping" @{}) | Out-Null; Check "request without token is rejected" $false }
		catch { Check "request without token is rejected (401)" ($_.Exception.Response.StatusCode.value__ -eq 401) }
		try { Invoke-Http (New-Request "ping" @{}) @{ Authorization = "Bearer wrong" } | Out-Null; Check "wrong token is rejected" $false }
		catch { Check "wrong token is rejected (401)" ($_.Exception.Response.StatusCode.value__ -eq 401) }
		try { Invoke-WebRequest -Uri "http://127.0.0.1:$Port/mcp" -Method Get -Headers @{ Authorization = "Bearer $token" } -UseBasicParsing | Out-Null; Check "GET is rejected" $false }
		catch { Check "GET is rejected (405)" ($_.Exception.Response.StatusCode.value__ -eq 405) }
		try { Invoke-Http (New-Request "ping" @{}) @{ Authorization = "Bearer $token"; Origin = "http://evil.example" } | Out-Null; Check "foreign Origin is rejected" $false }
		catch { Check "foreign Origin is rejected (403)" ($_.Exception.Response.StatusCode.value__ -eq 403) }
		$n = Invoke-Http '{"jsonrpc":"2.0","method":"notifications/initialized"}' @{ Authorization = "Bearer $token" }
		Check "notification gets 202" ($n.StatusCode -eq 202)
		$big = '{"jsonrpc":"2.0","id":1,"method":"ping","params":{"pad":"' + ('x' * (17 * 1024 * 1024)) + '"}}'
		try { Invoke-Http $big @{ Authorization = "Bearer $token" } | Out-Null; Check "oversized body is rejected" $false }
		catch { Check "oversized body is rejected (413)" ($_.Exception.Response.StatusCode.value__ -eq 413) ("(" + $_.Exception.Message + ")") }
		Remove-Variable big

		$script:send = {
			param($json)
			(Invoke-Http $json @{ Authorization = "Bearer $token" }).Content | ConvertFrom-Json
		}
		Test-Scenario "http headless"
		# ---- cancellation and time limit (HTTP handles requests in parallel, so a cancel arrives during a long call)
		Write-Host "[cancel and max_ms]"
		Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
		$hdr = @{ Authorization = "Bearer $token" }
		$longCall = '{"jsonrpc":"2.0","id":99999,"method":"tools/call","params":{"name":"run_until","arguments":{"conditions":[{"type":"NesInternalRam","address":0,"op":"eq","value":300}],"max_frames":360000}}}'
		$job = Start-Job -ScriptBlock { param($uri, $body, $h) (Invoke-WebRequest -Uri $uri -Method Post -Body $body -ContentType "application/json" -Headers $h -UseBasicParsing -TimeoutSec 120).Content } -ArgumentList "http://127.0.0.1:$Port/mcp", $longCall, $hdr
		Start-Sleep -Milliseconds 1500
		$sw = [Diagnostics.Stopwatch]::StartNew()
		Invoke-Http '{"jsonrpc":"2.0","method":"notifications/cancelled","params":{"requestId":99999,"reason":"test"}}' $hdr | Out-Null
		$null = Wait-Job $job -Timeout 60
		$cancelled = $null
		if ($job.State -eq "Completed") { $cancelled = (Receive-Job $job | ConvertFrom-Json) }
		Remove-Job $job -Force
		$cj = $null
		if ($cancelled) { $cj = $cancelled.result.content[0].text | ConvertFrom-Json }
		Check "notifications/cancelled stops a running run_until (stopped_by=cancelled, quickly)" ($cj -and $cj.stopped_by -eq "cancelled" -and $cj.frames_run -gt 0 -and $sw.ElapsedMilliseconds -lt 10000) ($cancelled | ConvertTo-Json -Compress -Depth 5)
		Check "the emulator is paused after a cancel" ($cj -and $cj.paused -eq $true -and (Get-Json (Invoke-Tool "get_status")).paused -eq $true)
		$f0 = (Get-Json (Invoke-Tool "get_status")).frame_count; Start-Sleep -Milliseconds 300
		Check "no frames run after a cancel" ((Get-Json (Invoke-Tool "get_status")).frame_count -eq $f0)
		$next = Get-Json (Invoke-Tool "run_frames" @{ frames = 3 })
		Check "a cancel does not leak into the next call" ($null -eq $next.stopped_by -and $next.frame_count -eq $f0 + 3) ($next | ConvertTo-Json -Compress)
		$t = Get-Json (Invoke-Tool "run_frames" @{ frames = 360000; max_ms = 500 })
		Check "run_frames max_ms stops early (stopped_by=timeout, paused)" ($t.stopped_by -eq "timeout" -and $t.frames_run -gt 0 -and $t.frames_run -lt 360000 -and $t.paused -eq $true) ($t | ConvertTo-Json -Compress)
		$t = Get-Json (Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "eq"; value = 300 }); max_frames = 360000; max_ms = 300 })
		Check "run_until max_ms stops early (stopped_by=timeout)" ($t.stopped_by -eq "timeout" -and $t.paused -eq $true) ($t | ConvertTo-Json -Compress)
		$t = Get-Json (Invoke-Tool "set_input" @{ sequence = @(@{ buttons = @("a"); frames = 360000 }); max_ms = 300 })
		Invoke-Tool "run_frames" @{ frames = 2 } | Out-Null
		Check "set_input max_ms stops early and releases the buttons" ($t.stopped_by -eq "timeout" -and (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 1 })).hex -eq "00") ($t | ConvertTo-Json -Compress)
		$r = Invoke-Tool "run_frames" @{ frames = 5; max_ms = -1 }
		Check "negative max_ms is an error" ($r.result.isError -eq $true)
		$full = Get-Json (Invoke-Tool "run_frames" @{ frames = 5; max_ms = 60000 })
		Check "a run that finishes inside max_ms has no stopped_by" ($null -eq $full.stopped_by)

		# ---- localhost, protocol version, progress (SSE)
		Write-Host "[localhost, protocol, progress]"
		$hdr = @{ Authorization = "Bearer $token" }
		$lh = Invoke-WebRequest -Uri "http://localhost:$Port/mcp" -Method Post -Body (New-Request "ping" @{}) -ContentType "application/json" -Headers $hdr -UseBasicParsing
		Check "ping works through http://localhost:PORT/mcp" ($lh.StatusCode -eq 200 -and $lh.Content -like '*"result"*')
		$lh = Invoke-WebRequest -Uri "http://localhost:$Port/mcp" -Method Post -Body (New-Request "tools/call" @{ name = "get_status"; arguments = @{} }) -ContentType "application/json" -Headers $hdr -UseBasicParsing
		Check "tools/call works through localhost" ($lh.Content -like '*rom_loaded*')
		$v6 = $false
		try { $c = New-Object Net.Sockets.TcpClient; $c.Connect("::1", $Port); $c.Close(); $v6 = $true } catch { }
		if ($v6) {
			$r6 = Invoke-WebRequest -Uri "http://[::1]:$Port/mcp" -Method Post -Body (New-Request "ping" @{}) -ContentType "application/json" -Headers $hdr -UseBasicParsing
			Check "ping works through http://[::1]:PORT/mcp when IPv6 is listening" ($r6.StatusCode -eq 200)
		} else { Write-Host "  note: server is not listening on ::1 (IPv4 only on this machine)" }
		$iv = (& { Invoke-Mcp "initialize" @{ protocolVersion = "2025-11-25"; capabilities = @{}; clientInfo = @{ name = "t"; version = "1" } } }).result.protocolVersion
		Check "initialize echoes protocol version 2025-11-25" ($iv -eq "2025-11-25")
		$iv = (Invoke-Mcp "initialize" @{ protocolVersion = "2099-01-01"; capabilities = @{}; clientInfo = @{ name = "t"; version = "1" } }).result.protocolVersion
		Check "an unknown protocol version gets the latest supported one" ($iv -eq "2025-11-25")

		Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
		$progressCall = '{"jsonrpc":"2.0","id":4242,"method":"tools/call","params":{"name":"run_frames","arguments":{"frames":360000,"max_ms":2500},"_meta":{"progressToken":"pt-1"}}}'
		$sse = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/mcp" -Method Post -Body $progressCall -ContentType "application/json" -Headers ($hdr + @{ Accept = "application/json, text/event-stream" }) -UseBasicParsing -TimeoutSec 60
		$events = @($sse.Content -split "`n`n" | Where-Object { $_.Trim() -ne "" })
		$datas = @($events | ForEach-Object { ($_ -split "`n" | Where-Object { $_ -like "data: *" } | Select-Object -First 1) -replace "^data: ", "" } | ForEach-Object { $_ | ConvertFrom-Json })
		$prog = @($datas | Where-Object { $_.method -eq "notifications/progress" })
		$final = @($datas | Where-Object { $_.id -eq 4242 })
		Check "progress is streamed as SSE when the client accepts it" ($sse.Headers["Content-Type"] -like "text/event-stream*" -and $prog.Count -ge 1) ($sse.Headers["Content-Type"] + " events=" + $events.Count)
		Check "progress notifications carry the client's token and growing progress" ($prog.Count -ge 1 -and $prog[0].params.progressToken -eq "pt-1" -and $prog[0].params.progress -gt 0 -and ($prog.Count -lt 2 -or $prog[-1].params.progress -gt $prog[0].params.progress))
		Check "the final response is the last SSE event" ($final.Count -eq 1 -and $datas[-1].id -eq 4242 -and ($final[0].result.content[0].text | ConvertFrom-Json).stopped_by -eq "timeout")
		$plain = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/mcp" -Method Post -Body $progressCall -ContentType "application/json" -Headers $hdr -UseBasicParsing -TimeoutSec 60
		Check "without Accept: text/event-stream the reply is plain JSON" ($plain.Headers["Content-Type"] -like "application/json*" -and ($plain.Content | ConvertFrom-Json).id -eq 4242)
		$noToken = $progressCall -replace ',"_meta":\{"progressToken":"pt-1"\}', ''
		$sse2 = Invoke-WebRequest -Uri "http://127.0.0.1:$Port/mcp" -Method Post -Body $noToken -ContentType "application/json" -Headers ($hdr + @{ Accept = "application/json, text/event-stream" }) -UseBasicParsing -TimeoutSec 60
		Check "without a progressToken no stream is started" ($sse2.Headers["Content-Type"] -like "application/json*")
		Check "the emulator is paused after the streamed call" ((Get-Json (Invoke-Tool "get_status")).paused -eq $true)

		# ---- tool annotations and structuredContent
		Write-Host "[annotations, structuredContent, batch]"
		$tools = (Invoke-Mcp "tools/list").result.tools
		$gs = $tools | Where-Object { $_.name -eq "get_status" }
		$lr = $tools | Where-Object { $_.name -eq "load_rom" }
		$wm = $tools | Where-Object { $_.name -eq "write_memory" }
		Check "tools/list: read-only tool is annotated readOnlyHint" ($gs.annotations.readOnlyHint -eq $true -and $gs.annotations.openWorldHint -eq $false)
		Check "tools/list: load_rom and write_memory are destructive" ($lr.annotations.destructiveHint -eq $true -and $lr.annotations.readOnlyHint -eq $false -and $wm.annotations.destructiveHint -eq $true)
		Check "tools/list: every tool has annotations and a title" (@($tools | Where-Object { -not $_.annotations -or -not $_.annotations.title }).Count -eq 0) (($tools | Where-Object { -not $_.annotations } | ForEach-Object { $_.name }) -join ",")
		Check "tools/list contains batch" (@($tools | Where-Object { $_.name -eq "batch" }).Count -eq 1)
		$st = Invoke-Tool "get_status"
		Check "JSON tool results carry structuredContent equal to the text" ($st.result.structuredContent.rom_loaded -eq $true -and $st.result.structuredContent.frame_count -eq (Get-Json $st).frame_count)
		Check "text tool results have no structuredContent" ($null -eq (Invoke-Tool "get_log").result.structuredContent)

		# ---- batch
		$b = Invoke-Tool "batch" @{ calls = @(@{ tool = "run_frames"; arguments = @{ frames = 2 } }, @{ tool = "read_memory"; arguments = @{ type = "NesInternalRam"; address = 0; length = 2 } }, @{ tool = "screenshot" }) }
		$types = @($b.result.content | ForEach-Object { $_.type })
		$texts = @($b.result.content | Where-Object { $_.type -eq "text" } | ForEach-Object { $_.text })
		Check "batch returns every call's result, with an image from screenshot" ($b.result.isError -eq $false -and $texts[0] -eq "[0] run_frames: ok" -and ($texts -contains "[1] read_memory: ok") -and ($texts -contains "[2] screenshot: ok") -and ($types -contains "image")) ($texts -join " | ")
		$b = Invoke-Tool "batch" @{ calls = @(@{ tool = "run_frames"; arguments = @{ frames = 1 } }, @{ tool = "read_memory"; arguments = @{ type = "NesInternalRam"; address = 999999 } }, @{ tool = "run_frames"; arguments = @{ frames = 100 } }) }
		$texts = @($b.result.content | Where-Object { $_.type -eq "text" } | ForEach-Object { $_.text })
		$fc = (Get-Json (Invoke-Tool "get_status")).frame_count
		Check "batch stops at the first error and skips the rest" ($b.result.isError -eq $true -and ($texts -contains "[1] read_memory: error") -and ($texts -contains "[2] run_frames: skipped")) ($texts -join " | ")
		$b = Invoke-Tool "batch" @{ stop_on_error = $false; calls = @(@{ tool = "no_such_tool" }, @{ tool = "batch"; arguments = @{ calls = @() } }, @{ tool = "run_frames"; arguments = @{ frames = 1 } }) }
		$texts = @($b.result.content | Where-Object { $_.type -eq "text" } | ForEach-Object { $_.text })
		Check "batch with stop_on_error=false continues; unknown and nested batch calls are errors" ($b.result.isError -eq $true -and ($texts -contains "[0] no_such_tool: error") -and ($texts -contains "[1] batch: error") -and ($texts -contains "[2] run_frames: ok")) ($texts -join " | ")
		Check "batch leaves the emulator paused" ((Get-Json (Invoke-Tool "get_status")).paused -eq $true)
		Check "batch rejects an empty list" ((Invoke-Tool "batch" @{ calls = @() }).result.isError -eq $true)
		Check "batch rejects a missing 'calls'" ((Invoke-Tool "batch" @{}).result.isError -eq $true)

		# ---- screenshot scale / crop
		function Get-PngSize($r) {
			$img = $r.result.content | Where-Object { $_.type -eq "image" }
			if (-not $img) { return "none" }
			$bytes = [Convert]::FromBase64String($img.data)
			return "$(([int]$bytes[18] -shl 8) + $bytes[19])x$(([int]$bytes[22] -shl 8) + $bytes[23])"
		}
		$full = Get-PngSize (Invoke-Tool "screenshot")
		Check "screenshot without arguments returns the full frame" ($full -eq "256x240") $full
		Check "screenshot scale=0.5 halves the size" ((Get-PngSize (Invoke-Tool "screenshot" @{ scale = 0.5 })) -eq "128x120")
		Check "screenshot scale=2 doubles the size" ((Get-PngSize (Invoke-Tool "screenshot" @{ scale = 2 })) -eq "512x480")
		Check "screenshot crop returns the area" ((Get-PngSize (Invoke-Tool "screenshot" @{ crop = @{ x = 10; y = 20; width = 30; height = 40 } })) -eq "30x40")
		Check "screenshot crop + scale (crop first)" ((Get-PngSize (Invoke-Tool "screenshot" @{ crop = @{ x = 0; y = 0; width = 16; height = 16 }; scale = 4 })) -eq "64x64")
		Check "screenshot rejects scale out of range" ((Invoke-Tool "screenshot" @{ scale = 5 }).result.isError -eq $true)
		Check "screenshot rejects a crop outside of the frame" ((Invoke-Tool "screenshot" @{ crop = @{ x = 250; y = 0; width = 20; height = 10 } }).result.isError -eq $true)
		Check "screenshot rejects a crop that is not an object" ((Invoke-Tool "screenshot" @{ crop = 5 }).result.isError -eq $true)

		# ---- run_until screen_changed (the test ROM never draws anything: the screen only changes when the backdrop colour does)
		$r = Invoke-Tool "run_until" @{ max_frames = 10 }
		Check "run_until without conditions and without screen_changed is an error" ($r.result.isError -eq $true)
		$su = Get-Json (Invoke-Tool "run_until" @{ screen_changed = $true; max_frames = 10 })
		Check "run_until screen_changed on a static screen runs to max_frames" ($su.stopped_by -eq "max_frames" -and $su.frames_run -eq 10 -and $su.screen_changed -eq $false) ($su | ConvertTo-Json -Compress -Depth 4)
		$pal = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesPaletteRam"; address = 0 })).hex
		$newPal = if ($pal -eq "16") { "2A" } else { "16" }
		Invoke-Tool "write_memory" @{ type = "NesPaletteRam"; address = 0; hex = $newPal } | Out-Null
		$su = Get-Json (Invoke-Tool "run_until" @{ screen_changed = $true; max_frames = 30 })
		Check "run_until screen_changed stops when the picture changes" ($su.stopped_by -eq "condition" -and $su.frames_run -ge 1 -and $su.frames_run -le 2 -and $su.screen_changed -eq $true -and $su.paused -eq $true) ($su | ConvertTo-Json -Compress -Depth 4)
		$su = Get-Json (Invoke-Tool "run_until" @{ screen_changed = $true; mode = "all"; conditions = @(@{ type = "NesInternalRam"; address = 0; op = "eq"; value = 300 }); max_frames = 5 })
		Check "screen_changed combined with mode=all needs the memory condition too" ($su.stopped_by -eq "max_frames")
		# ROM switching on the same server instance, other consoles ($loopPc = address inside the endless loop)
		Test-ConsoleSmoke "gameboy" $gbRom "Gameboy" "GbHighRam" @("PC", "SP", "HL") '0x0152'
		Test-ConsoleSmoke "snes" $snesRom "Snes" "SnesWorkRam" @("PC", "SP", "A", "X", "Y") '0x8003'
		Test-RomSmoke "nes-rom" "Adventure Island (U) [!].nes" "Nes" @("PC", "A", "X", "Y", "SP", "PS")
		Test-RomSmoke "gbc-rom" "Bugs Bunny - Crazy Castle 3 (J) [C][!].gbc" "Gameboy" @("PC", "SP", "HL")
		Test-RomSmoke "pce-rom" "Bomberman (U).pce" "PcEngine" @("PC", "A", "X", "Y", "SP")
		Test-RomSmoke "sms-rom" "Alien Syndrome (UEB) [!].sms" "Sms" @("PC", "SP", "HL", "IX")
		Test-RomSmoke "ws-rom" "Makaimura for WonderSwan (Japan).ws" "Ws" @("PC", "AX", "CS", "IP")
		# GBA needs the BIOS next to the exe (Firmware\gba_bios.bin), otherwise the game crashes immediately
		if (Test-Path (Join-Path (Split-Path $Exe) "Firmware\gba_bios.bin")) {
			Test-RomSmoke "gba-rom" "0050 - Super Mario Advance (UE).gba" "Gba" @("PC", "SP", "R0", "CPSR")
		} else { Write-Host "  skip gba-rom (no Firmware\gba_bios.bin next to Mesen.exe)" }
	} finally {
		if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force }
	}

	# ---- default time limit (MESEN_MCP_MAX_MS) --------------------------------------------------------------
	Write-Host "[default max_ms]"
	$limPort = $Port + 2
	$env:MESEN_MCP_MAX_MS = "600"
	$lp = Start-Process -FilePath $Exe -ArgumentList "--mcp-http=$limPort" -PassThru -WindowStyle Hidden
	Remove-Item Env:\MESEN_MCP_MAX_MS
	try {
		if (-not (Wait-Port $limPort)) { throw "default-limit MCP server did not start on port $limPort" }
		$script:send = { param($json) (Invoke-WebRequest -Uri "http://127.0.0.1:$limPort/mcp" -Method Post -Body $json -ContentType "application/json" -UseBasicParsing -TimeoutSec 120).Content | ConvertFrom-Json }
		Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
		$t = Get-Json (Invoke-Tool "run_frames" @{ frames = 360000 })
		Check "a long run without max_ms stops at the default limit (stopped_by=timeout, paused)" ($t.stopped_by -eq "timeout" -and $t.frames_run -lt 360000 -and $t.paused -eq $true) ($t | ConvertTo-Json -Compress)
		$t = Get-Json (Invoke-Tool "run_frames" @{ frames = 360000; max_ms = 1200 })
		Check "an explicit max_ms overrides the default" ($t.stopped_by -eq "timeout")
		$t = Get-Json (Invoke-Tool "run_frames" @{ frames = 20000; max_ms = 0 })
		Check "max_ms 0 disables the limit" ($null -eq $t.stopped_by -and $t.paused -eq $true) ($t | ConvertTo-Json -Compress)
		$d = ((Invoke-Mcp "tools/list").result.tools | Where-Object { $_.name -eq "run_frames" }).inputSchema.properties.max_ms.description
		Check "the max_ms description states the default" ($d -like "*Default 600*") $d
	} finally {
		if (-not $lp.HasExited) { Stop-Process -Id $lp.Id -Force }
	}

	# ---- idle release of the debugger (headless, MESEN_MCP_DEBUGGER_IDLE_SEC=1) -------------------------------
	Write-Host "[debugger idle release]"
	$idlePort = $Port + 1
	$env:MESEN_MCP_DEBUGGER_IDLE_SEC = "1"
	$ip = Start-Process -FilePath $Exe -ArgumentList "--mcp-http=$idlePort" -PassThru -WindowStyle Hidden
	Remove-Item Env:\MESEN_MCP_DEBUGGER_IDLE_SEC
	try {
		if (-not (Wait-Port $idlePort)) { throw "idle-release MCP server did not start on port $idlePort" }
		$script:send = { param($json) (Invoke-WebRequest -Uri "http://127.0.0.1:$idlePort/mcp" -Method Post -Body $json -ContentType "application/json" -UseBasicParsing).Content | ConvertFrom-Json }
		# fresh server: input without the debugger (pad.nes copies button A of controller 1 to RAM[1])
		Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
		Invoke-Tool "run_frames" @{ frames = 2 } | Out-Null
		$idle = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 1 })).hex
		Invoke-Tool "set_input" @{ buttons = @("a"); frames = 3 } | Out-Null
		$held = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 1 })).hex
		Invoke-Tool "set_input" @{ buttons = @("b", "start"); frames = 2 } | Out-Null
		$other = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 1 })).hex
		Check "set_input presses A without the debugger (only while held, only A)" ($idle -eq "00" -and $held -eq "01" -and $other -eq "00") "(idle=$idle held=$held b+start=$other)"
		Check "set_input does not start the debugger" ((Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false)
		Invoke-Tool "search_bytes" @{ type = "NesInternalRam"; pattern = "00 ??" } | Out-Null
		Invoke-Tool "memory_snapshot" @{ name = "s"; type = "NesInternalRam"; length = 256 } | Out-Null
		Invoke-Tool "memory_diff" @{ name = "s" } | Out-Null
		Invoke-Tool "run_frames" @{ frames = 4; capture_every = 2 } | Out-Null
		Check "search_bytes, snapshots and capture_every do not start the debugger" ((Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false)
		Invoke-Tool "delete_snapshot" @{ name = "s" } | Out-Null
		# ---- gameplay helpers without the debugger: watch list, set_input sequence, run_until
		$w = Invoke-Tool "set_watch" @{ entries = @(@{ name = "counter"; type = "NesInternalRam"; address = 0 }, @{ name = "a"; type = "NesInternalRam"; address = 1 }) }
		Check "set_watch accepts entries" ($w.result.isError -ne $true) (Get-Text $w)
		$f0 = (Get-Json (Invoke-Tool "get_status")).frame_count
		$c0 = (Get-Json (Invoke-Tool "get_watch")).watch.counter
		$st = Get-Json (Invoke-Tool "run_frames" @{ frames = 5 })
		Check "watch values are added to the status reply" ((($st.watch.counter - $c0 + 256) % 256) -eq 5 -and $st.watch.a -eq 0) ($st | ConvertTo-Json -Compress -Depth 4)
		$r = Invoke-Tool "set_watch" @{ entries = @(@{ name = "reg"; type = "NesMemory"; address = '$2002' }) }
		Check "set_watch rejects a CPU address that is a register" ($r.result.isError -eq $true)
		$r = Invoke-Tool "set_watch" @{ append = $true; entries = @(@{ name = "cpu_counter"; type = "NesMemory"; address = 0 }) }
		Check "set_watch accepts a CPU address space address" ($r.result.isError -ne $true)
		$st = Get-Json (Invoke-Tool "run_frames" @{ frames = 3 })
		Check "a CPU-space watch follows the same value as the RAM watch and does not start the debugger" ($st.watch.cpu_counter -eq $st.watch.counter -and $st.debugger_active -eq $false) ($st | ConvertTo-Json -Compress -Depth 4)
		Invoke-Tool "set_watch" @{ entries = @(@{ name = "counter"; type = "NesInternalRam"; address = 0 }, @{ name = "a"; type = "NesInternalRam"; address = 1 }) } | Out-Null
		$r = Invoke-Tool "set_watch" @{ entries = @(@{ label = "no_such_label" }) }
		Check "set_watch rejects an unknown label" ($r.result.isError -eq $true)
		$r = Invoke-Tool "set_watch" @{ entries = @(@{ name = "x"; type = "NesInternalRam"; address = 5000 }) }
		Check "set_watch rejects an address outside the memory" ($r.result.isError -eq $true)
		$r = Invoke-Tool "set_watch" @{ entries = @(@{ name = "w"; type = "NesInternalRam"; address = 0; size = 2 }) ; append = $true }
		Check "set_watch append keeps the other entries" (@((Get-Json $r).entries).Count -eq 3) (Get-Text $r)
		Invoke-Tool "set_watch" @{ entries = @(@{ name = "counter"; type = "NesInternalRam"; address = 0 }, @{ name = "a"; type = "NesInternalRam"; address = 1 }) } | Out-Null

		# set_input sequence: held for the steps that press A, nothing during the empty step
		$f0 = (Get-Json (Invoke-Tool "get_status")).frame_count
		$st = Get-Json (Invoke-Tool "set_input" @{ sequence = @(@{ buttons = @("a"); frames = 2 }, @{ buttons = @(); frames = 1 }, @{ buttons = @("a"); frames = 1 }) })
		Check "set_input sequence runs every step (4 frames, A held in the last one)" (($st.frame_count - $f0) -eq 4 -and $st.watch.a -eq 1) ($st | ConvertTo-Json -Compress -Depth 4)
		$st = Get-Json (Invoke-Tool "set_input" @{ sequence = @(@{ buttons = @("a"); frames = 2 }, @{ buttons = @(); frames = 2 }) })
		Check "set_input sequence ending with a wait releases the button" ($st.watch.a -eq 0) ($st | ConvertTo-Json -Compress -Depth 4)
		$st = Get-Json (Invoke-Tool "run_frames" @{ frames = 2 })
		Check "set_input sequence leaves no button held" ($st.watch.a -eq 0)
		$r = Invoke-Tool "set_input" @{ buttons = @("a"); sequence = @(@{ buttons = @("a") }) }
		Check "set_input rejects buttons together with sequence" ($r.result.isError -eq $true)
		$r = Invoke-Tool "set_input" @{ frames = 2 }
		Check "set_input needs buttons or sequence" ($r.result.isError -eq $true)
		$r = Invoke-Tool "set_input" @{ sequence = @(@{ buttons = @("a"); frames = 1 }, @{ buttons = @("banana"); frames = 1 }) }
		Check "set_input sequence rejects an unknown button before running anything" ($r.result.isError -eq $true -and (Get-Json (Invoke-Tool "get_status")).frame_count -eq $st.frame_count)

		# run_until
		$st = Get-Json (Invoke-Tool "get_status")
		$target = ($st.watch.counter + 10) % 256
		$ru = Get-Json (Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "eq"; value = $target }); max_frames = 100 })
		Check "run_until stops when the condition is met" ($ru.stopped_by -eq "condition" -and $ru.frames_run -eq 10 -and $ru.paused -eq $true -and $ru.watch.counter -eq $target) ($ru | ConvertTo-Json -Compress -Depth 5)
		Check "run_until advanced the frame counter by frames_run" (($ru.frame_count - $st.frame_count) -eq 10)
		$ru = Get-Json (Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "eq"; value = 300 }); max_frames = 5 })
		Check "run_until gives up after max_frames" ($ru.stopped_by -eq "max_frames" -and $ru.frames_run -eq 5 -and $ru.paused -eq $true) ($ru | ConvertTo-Json -Compress -Depth 5)
		$ru = Get-Json (Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "changed" }); max_frames = 5 })
		Check "run_until changed: the counter changes after one frame" ($ru.stopped_by -eq "condition" -and $ru.frames_run -eq 1)
		$ru = Get-Json (Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "unchanged" }); max_frames = 5 })
		Check "run_until returns at once when the condition already holds" ($ru.stopped_by -eq "condition" -and $ru.frames_run -eq 0)
		$ru = Get-Json (Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 1; op = "eq"; value = 1 }); buttons = @("a"); max_frames = 20 })
		Check "run_until holds buttons while running" ($ru.stopped_by -eq "condition" -and $ru.frames_run -ge 1 -and $ru.frames_run -le 3) ($ru | ConvertTo-Json -Compress -Depth 5)
		$st = Get-Json (Invoke-Tool "run_frames" @{ frames = 2 })
		Check "run_until releases the buttons afterwards" ($st.watch.a -eq 0)
		$ru = Get-Json (Invoke-Tool "run_until" @{ mode = "all"; conditions = @(@{ type = "NesInternalRam"; address = 0; op = "changed" }, @{ type = "NesInternalRam"; address = 1; op = "eq"; value = 7 }); max_frames = 3 })
		Check "run_until mode all needs every condition" ($ru.stopped_by -eq "max_frames" -and $ru.frames_run -eq 3)
		$r = Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "eq"; value = 1 }) }
		Check "run_until requires max_frames" ($r.result.isError -eq $true)
		$r = Invoke-Tool "run_until" @{ conditions = @(); max_frames = 5 }
		Check "run_until requires a condition" ($r.result.isError -eq $true)
		$r = Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "eq" }); max_frames = 5 }
		Check "run_until: eq needs a value" ($r.result.isError -eq $true)
		$r = Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesInternalRam"; address = 0; op = "sideways"; value = 1 }); max_frames = 5 }
		Check "run_until rejects an unknown operator" ($r.result.isError -eq $true)
		$r = Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesMemory"; address = '$2002'; op = "eq"; value = 1 }); max_frames = 5 }
		Check "run_until rejects a CPU register address" ($r.result.isError -eq $true)
		$f0 = (Get-Json (Invoke-Tool "get_status")).frame_count
		$cv = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0 })).hex
		$ru = Get-Json (Invoke-Tool "run_until" @{ conditions = @(@{ type = "NesMemory"; address = '$800'; op = "changed" }); max_frames = 10 })
		Check "run_until works on a CPU address space (RAM mirror) without the debugger" ($ru.stopped_by -eq "condition" -and $ru.frames_run -eq 1 -and $ru.debugger_active -eq $false) ($ru | ConvertTo-Json -Compress -Depth 4)
		$r = Invoke-Tool "run_until" @{ mode = "some"; conditions = @(@{ type = "NesInternalRam"; address = 0; op = "eq"; value = 1 }); max_frames = 5 }
		Check "run_until rejects an unknown mode" ($r.result.isError -eq $true)

		$st = Get-Json (Invoke-Tool "clear_watch")
		Check "clear_watch empties the list" (@($st.entries).Count -eq 0)
		Check "status has no watch after clear_watch" ($null -eq (Get-Json (Invoke-Tool "get_status")).watch)
		Invoke-Tool "set_watch" @{ entries = @(@{ name = "counter"; type = "NesInternalRam"; address = 0 }) } | Out-Null
		Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
		Check "load_rom clears the watch list" ($null -eq (Get-Json (Invoke-Tool "get_status")).watch)
		Check "watch, set_input sequence and run_until do not start the debugger" ((Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false)

		# ---- value search without the debugger
		$r = Invoke-Tool "memory_search_results"
		Check "memory_search_results needs a running search" ($r.result.isError -eq $true)
		$r = Invoke-Tool "memory_search_filter" @{ op = "changed" }
		Check "memory_search_filter needs a running search" ($r.result.isError -eq $true)
		$s0 = Get-Json (Invoke-Tool "memory_search_start" @{ type = "NesInternalRam" })
		Check "memory_search_start snapshots the region" ($s0.region_size -eq 2048 -and $s0.candidates -eq 2048) ($s0 | ConvertTo-Json -Compress)
		Invoke-Tool "run_frames" @{ frames = 1 } | Out-Null
		$s1 = Get-Json (Invoke-Tool "memory_search_filter" @{ op = "changed"; limit = 1000 })
		Check "memory_search_filter changed finds the frame counter" ($s1.candidates -ge 1 -and @($s1.results | Where-Object { $_.address -eq "0x0" }).Count -eq 1) ($s1 | ConvertTo-Json -Compress -Depth 4)
		Invoke-Tool "run_frames" @{ frames = 1 } | Out-Null
		$s2 = Get-Json (Invoke-Tool "memory_search_filter" @{ op = "increased"; by = 1; limit = 1000 })
		Check "memory_search_filter increased by 1 keeps the frame counter" (@($s2.results | Where-Object { $_.address -eq "0x0" }).Count -eq 1 -and $s2.candidates -le $s1.candidates) ($s2 | ConvertTo-Json -Compress -Depth 4)
		Invoke-Tool "run_frames" @{ frames = 1 } | Out-Null
		$s3 = Get-Json (Invoke-Tool "memory_search_results" @{ limit = 5 })
		$item = @($s3.results | Where-Object { $_.address -eq "0x0" })[0]
		Check "memory_search_results shows the snapshot and the live value" ((($item.value - $item.snapshot + 256) % 256) -eq 1) ($s3 | ConvertTo-Json -Compress -Depth 4)
		$s4 = Get-Json (Invoke-Tool "memory_search_filter" @{ op = "decreased" })
		Check "memory_search_filter can leave no candidates" ($s4.candidates -eq 0 -and @($s4.results).Count -eq 0)
		Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$0123'; hex = "42" } | Out-Null
		Invoke-Tool "memory_search_start" @{ type = "NesInternalRam" } | Out-Null
		$s5 = Get-Json (Invoke-Tool "memory_search_filter" @{ op = "eq"; value = 66; limit = 1000 })
		Check "memory_search_filter eq finds a written value" (@($s5.results | Where-Object { $_.address -eq "0x123" }).Count -eq 1) ($s5 | ConvertTo-Json -Compress -Depth 4)
		Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$0200'; hex = "34 12" } | Out-Null
		Invoke-Tool "memory_search_start" @{ type = "NesInternalRam"; size = 2 } | Out-Null
		$s6 = Get-Json (Invoke-Tool "memory_search_filter" @{ op = "eq"; value = '$1234'; limit = 1000 })
		Check "memory_search size 2 reads little-endian values" (@($s6.results | Where-Object { $_.address -eq "0x200" }).Count -eq 1 -and $s6.candidates -ge 1) ($s6 | ConvertTo-Json -Compress -Depth 4)
		$r = Invoke-Tool "memory_search_start" @{ type = "NesMemory" }
		Check "memory_search_start rejects a CPU address space" ($r.result.isError -eq $true)
		$r = Invoke-Tool "memory_search_start" @{ type = "NesInternalRam"; size = 3 }
		Check "memory_search_start rejects size 3" ($r.result.isError -eq $true)
		$r = Invoke-Tool "memory_search_filter" @{ op = "sideways" }
		Check "memory_search_filter rejects an unknown operator" ($r.result.isError -eq $true)
		$r = Invoke-Tool "memory_search_filter" @{ op = "eq" }
		Check "memory_search_filter: eq needs a value" ($r.result.isError -eq $true)
		$r = Invoke-Tool "memory_search_filter" @{ op = "eq"; value = 1; by = 1 }
		Check "memory_search_filter: by only goes with increased/decreased" ($r.result.isError -eq $true)
		Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
		$r = Invoke-Tool "memory_search_results"
		Check "load_rom ends the running search" ($r.result.isError -eq $true)

		# ---- save states in memory slots
		$f0 = (Get-Json (Invoke-Tool "get_status")).frame_count
		$c0 = (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0 })).hex
		Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$30'; hex = "7E" } | Out-Null
		$r = Invoke-Tool "save_state" @{ slot = "try_1" }
		Check "save_state saves into a slot" ($r.result.isError -ne $true) (Get-Text $r)
		Invoke-Tool "run_frames" @{ frames = 10 } | Out-Null
		Invoke-Tool "write_memory" @{ type = "NesInternalRam"; address = '$30'; hex = "00" } | Out-Null
		$st = Get-Json (Invoke-Tool "load_state" @{ slot = "try_1" })
		Check "load_state from a slot restores the frame counter" ($st.frame_count -eq $f0 -and $st.paused -eq $true) "(saved $f0, got $($st.frame_count))"
		Check "load_state from a slot restores memory" ((Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = 0 })).hex -eq $c0 -and (Get-Json (Invoke-Tool "read_memory" @{ type = "NesInternalRam"; address = '$30' })).hex -eq "7E")
		$sl = Get-Json (Invoke-Tool "list_state_slots")
		Check "list_state_slots lists the slot with its size" (@($sl.slots).Count -eq 1 -and $sl.slots[0].slot -eq "try_1" -and $sl.slots[0].bytes -gt 1000) ($sl | ConvertTo-Json -Compress -Depth 4)
		Invoke-Tool "save_state" @{ slot = "try_1" } | Out-Null
		Check "saving into an existing slot replaces it" (@((Get-Json (Invoke-Tool "list_state_slots")).slots).Count -eq 1)
		$r = Invoke-Tool "load_state" @{ slot = "nope" }
		Check "load_state rejects an unknown slot" ($r.result.isError -eq $true)
		$r = Invoke-Tool "save_state" @{ slot = "a"; path = (Join-Path $work "x.mss") }
		Check "save_state rejects slot together with path" ($r.result.isError -eq $true)
		$r = Invoke-Tool "save_state" @{ }
		Check "save_state needs a path or a slot" ($r.result.isError -eq $true)
		$r = Invoke-Tool "save_state" @{ slot = "bad name!" }
		Check "save_state rejects an invalid slot name" ($r.result.isError -eq $true)
		$r = Invoke-Tool "delete_state_slot" @{ slot = "nope" }
		Check "delete_state_slot rejects an unknown slot" ($r.result.isError -eq $true)
		$r = Invoke-Tool "delete_state_slot" @{ slot = "try_1" }
		Check "delete_state_slot deletes a slot" ($r.result.isError -ne $true -and @((Get-Json (Invoke-Tool "list_state_slots")).slots).Count -eq 0)
		Invoke-Tool "save_state" @{ slot = "s1" } | Out-Null
		Invoke-Tool "save_state" @{ slot = "s2" } | Out-Null
		Invoke-Tool "delete_state_slot" @{ all = $true } | Out-Null
		Check "delete_state_slot all empties the list" (@((Get-Json (Invoke-Tool "list_state_slots")).slots).Count -eq 0)
		Invoke-Tool "save_state" @{ slot = "s3" } | Out-Null
		Invoke-Tool "load_rom" @{ path = $padRom } | Out-Null
		Check "load_rom clears the state slots" (@((Get-Json (Invoke-Tool "list_state_slots")).slots).Count -eq 0)
		Check "value search and state slots do not start the debugger" ((Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false)
		Invoke-Tool "load_rom" @{ path = $rom } | Out-Null
		Invoke-Tool "set_label" @{ name = "idle_lab"; address = '$C020' } | Out-Null
		Check "debugger is active after a debug tool" ((Get-Json (Invoke-Tool "get_status")).debugger_active -eq $true)
		Start-Sleep -Seconds 4
		Check "debugger is released after the idle time" ((Get-Json (Invoke-Tool "get_status")).debugger_active -eq $false)
		Invoke-Tool "run_frames" @{ frames = 3 } | Out-Null
		$ev = Get-Json (Invoke-Tool "evaluate" @{ expression = "idle_lab" })
		Check "labels survive the release (debugger restarted on demand)" ($ev.value -eq 0xC020 -or $ev.value -eq 0x8020) "(got $($ev.value))"
		Check "state is paused after the release/restart" ((Get-Json (Invoke-Tool "get_status")).paused -eq $true)
		Invoke-Tool "set_breakpoint" @{ address = '$C020' } | Out-Null
		Start-Sleep -Seconds 4
		Check "debugger is kept while a breakpoint exists" ((Get-Json (Invoke-Tool "get_status")).debugger_active -eq $true)
	} finally {
		if (-not $ip.HasExited) { Stop-Process -Id $ip.Id -Force }
	}

	# ---- stdio (headless) ---------------------------------------------------------------------------------
	$psi = New-Object Diagnostics.ProcessStartInfo $Exe, "--mcp"
	$psi.RedirectStandardInput = $true; $psi.RedirectStandardOutput = $true; $psi.UseShellExecute = $false; $psi.CreateNoWindow = $true
	$sp = [Diagnostics.Process]::Start($psi)
	try {
		$script:stdioLines = New-Object Collections.Generic.List[string]
		$script:send = {
			param($json)
			$sp.StandardInput.WriteLine($json); $sp.StandardInput.Flush()
			$t = $sp.StandardOutput.ReadLineAsync()
			if (-not $t.Wait(120000)) { throw "stdio: no response" }
			$script:stdioLines.Add($t.Result)
			$t.Result | ConvertFrom-Json
		}
		Test-Scenario "stdio headless"
		Test-FcLink
		Check "stdio stdout contained only JSON-RPC lines" (@($script:stdioLines | Where-Object { -not $_.StartsWith('{"jsonrpc"') }).Count -eq 0)
		# progress over stdio: a notification line arrives before the response of the call that carried a progressToken
		$sp.StandardInput.WriteLine((New-Request "tools/call" @{ name = "load_rom"; arguments = @{ path = $padRom } })); $sp.StandardInput.Flush()
		$null = $sp.StandardOutput.ReadLine()
		$sp.StandardInput.WriteLine('{"jsonrpc":"2.0","id":777,"method":"tools/call","params":{"name":"run_frames","arguments":{"frames":360000,"max_ms":2500},"_meta":{"progressToken":5}}}'); $sp.StandardInput.Flush()
		$seen = @()
		while ($true) {
			$t = $sp.StandardOutput.ReadLineAsync()
			if (-not $t.Wait(60000)) { throw "stdio: no response to the progress call" }
			$seen += $t.Result
			if ($t.Result -like '*"id":777*') { break }
		}
		$pl = @($seen | Where-Object { $_ -like '*notifications/progress*' })
		Check "stdio sends progress notification lines before the response" ($pl.Count -ge 1 -and ($pl[0] | ConvertFrom-Json).params.progressToken -eq 5 -and $seen[-1] -like '*"id":777*') ($seen.Count.ToString() + " lines")
	} finally {
		try { $sp.StandardInput.Close() } catch { }
		if (-not $sp.WaitForExit(10000)) { Stop-Process -Id $sp.Id -Force }
	}
	# ---- Mesen.exe --mcp-install (writes the agent configuration; needs no running server) -------------------
	Write-Host "[mcp-install]"
	function Invoke-Install([string[]]$InstallArgs) {
		$o = Join-Path $work "install_out.txt"; $e = Join-Path $work "install_err.txt"
		$p = Start-Process -FilePath $Exe -ArgumentList $InstallArgs -Wait -PassThru -WindowStyle Hidden -RedirectStandardOutput $o -RedirectStandardError $e
		[pscustomobject]@{ Code = $p.ExitCode; Out = (Get-Content -Raw $o); Err = (Get-Content -Raw $e) }
	}
	$proj = Join-Path $work "agentproj"
	New-Item -ItemType Directory -Force $proj | Out-Null
	$r = Invoke-Install @("--mcp-install", "`"$proj`"")
	Check "--mcp-install creates .mcp.json and reports it" ($r.Code -eq 0 -and $r.Out -like "*Created*" -and (Test-Path (Join-Path $proj ".mcp.json"))) ($r.Out + $r.Err)
	$cfg = Get-Content -Raw (Join-Path $proj ".mcp.json") | ConvertFrom-Json
	Check "--mcp-install writes a stdio entry that points to this exe" ($cfg.mcpServers.mesen.command -eq $Exe -and $cfg.mcpServers.mesen.args[0] -eq "--mcp" -and $cfg.mcpServers.mesen.type -eq "stdio")
	$r = Invoke-Install @("--mcp-install", "`"$proj`"")
	Check "--mcp-install is idempotent" ($r.Code -eq 0 -and $r.Out -like "*Already configured*")
	Set-Content -Path (Join-Path $proj ".mcp.json") -Value '{ "mcpServers": { "other": { "command": "x" } } }'
	$r = Invoke-Install @("--mcp-install", "`"$proj`"")
	$cfg = Get-Content -Raw (Join-Path $proj ".mcp.json") | ConvertFrom-Json
	Check "--mcp-install keeps the other servers of an existing file" ($r.Code -eq 0 -and $cfg.mcpServers.other.command -eq "x" -and $cfg.mcpServers.mesen.command -eq $Exe)
	$r = Invoke-Install @("--mcp-install", "`"$proj`"", "--client", "vscode", "--http", "--port", "9123", "--token", "T0K")
	$cfg = Get-Content -Raw (Join-Path $proj ".vscode\mcp.json") | ConvertFrom-Json
	Check "--mcp-install --client vscode --http writes servers.mesen with url and token" ($r.Code -eq 0 -and $cfg.servers.mesen.url -eq "http://127.0.0.1:9123/mcp" -and $cfg.servers.mesen.headers.Authorization -eq "Bearer T0K" -and $r.Out -like "*token*")
	$r = Invoke-Install @("--mcp-install", "`"$proj`"", "--client", "gemini", "--dry-run")
	Check "--mcp-install --dry-run prints the file and writes nothing" ($r.Code -eq 0 -and $r.Out -like "*Would write*" -and -not (Test-Path (Join-Path $proj ".gemini")))
	New-Item -ItemType Directory -Force (Join-Path $proj ".cursor") | Out-Null
	Set-Content -Path (Join-Path $proj ".cursor\mcp.json") -Value "not json"
	$r = Invoke-Install @("--mcp-install", "`"$proj`"", "--client", "cursor")
	Check "--mcp-install refuses to overwrite an invalid file" ($r.Code -eq 1 -and $r.Err -like "*left untouched*" -and (Get-Content -Raw (Join-Path $proj ".cursor\mcp.json")).Trim() -eq "not json") ($r.Err)
	Check "--mcp-install with an unknown client exits with 2" ((Invoke-Install @("--mcp-install", "`"$proj`"", "--client", "nope")).Code -eq 2)
	$r = Invoke-Install @("--mcp-install", "`"$(Join-Path $work 'missing_dir')`"")
	Check "--mcp-install with a missing folder exits with 1" ($r.Code -eq 1 -and $r.Err -like "*does not exist*")

	# ---- generated docs are up to date ---------------------------------------------------------------------
	Write-Host "[generated agent docs]"
	$genPort = $Port + 7
	$gen = Join-Path $docsDir "tools\Generate-AgentDocs.ps1"
	$genOut = & powershell -NoProfile -ExecutionPolicy Bypass -File $gen -Check -Exe $Exe -Port $genPort -RomsDir $RomsDir 2>&1
	Check "docs/agents generated pages are up to date (run docs\agents\tools\Generate-AgentDocs.ps1 when this fails)" ($LASTEXITCODE -eq 0) (($genOut | Out-String).Trim())
} finally {
	Remove-Item -Recurse -Force $work -ErrorAction SilentlyContinue
}

Write-Host ""
Write-Host "Passed: $script:passed  Failed: $($script:failed.Count)"
if ($script:failed.Count -gt 0) {
	$script:failed | ForEach-Object { Write-Host " - $_" -ForegroundColor Red }
	exit 1
}
exit 0
