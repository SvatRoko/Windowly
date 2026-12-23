# Builds the optimized app into dist\, or into -Out. Closes a copy running from there first and starts it again after.
param([string]$Out)
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$dist = if ($Out) { [IO.Path]::GetFullPath($Out) } else { Join-Path $root 'dist' }

function Get-DistProcess {
    Get-Process Windowly, Windowly.Studio -ErrorAction SilentlyContinue |
        Where-Object { $_.Path -and $_.Path.StartsWith("$dist\", 'OrdinalIgnoreCase') }
}

$running = @(Get-DistProcess)
$restart = [bool]($running | Where-Object ProcessName -eq 'Windowly')
$running | Where-Object ProcessName -eq 'Windowly.Studio' | ForEach-Object { [void]$_.CloseMainWindow() }
if ($restart) { & "$dist\Windowly.exe" --quit }
if ($running) { $running | Wait-Process -Timeout 10 }

# The native linker step looks for vswhere.exe on PATH, where Visual Studio doesn't put it.
$env:PATH += ";${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer"

# The agent (native) and Studio (WPF) share Core, so they are published one after the other.
dotnet publish "$root\src\Windowly.Agent" -c Release -o $dist -p:DebugType=none --nologo -v q
if ($LASTEXITCODE) { throw 'Agent build failed' }
dotnet publish "$root\src\Windowly.Studio" -c Release -o "$dist\Studio" -p:DebugType=none --nologo -v q
if ($LASTEXITCODE) { throw 'Studio build failed' }

if ($restart) { Start-Process "$dist\Windowly.exe" }
Get-ChildItem $dist -Recurse -File | Select-Object @{n='File';e={$_.FullName.Substring($dist.Length+1)}}, @{n='KB';e={[int]($_.Length/1KB)}}
