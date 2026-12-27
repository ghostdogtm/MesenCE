# Rebuilds link_test.nes (committed, so the tests do not need cc65).
# Needs ca65/ld65 from cc65: in PATH, or pass -Cc65Bin, or set CC65_HOME.
param([string]$Cc65Bin = $(if ($env:CC65_HOME) { Join-Path $env:CC65_HOME 'bin' } else { '' }))
$ErrorActionPreference = 'Stop'
$ca65 = if ($Cc65Bin) { Join-Path $Cc65Bin 'ca65.exe' } else { 'ca65' }
$ld65 = if ($Cc65Bin) { Join-Path $Cc65Bin 'ld65.exe' } else { 'ld65' }
Push-Location $PSScriptRoot
try {
	& $ca65 -o link_test.o link_test.s
	if ($LASTEXITCODE) { throw 'ca65 failed' }
	& $ld65 -C nrom.cfg -o link_test.nes link_test.o
	if ($LASTEXITCODE) { throw 'ld65 failed' }
} finally {
	Remove-Item link_test.o -ErrorAction SilentlyContinue
	Pop-Location
}
