# Builds TomorrowOS Host for Windows and packs it into one shareable installer:
#   build\windows\TomorrowOS-Windows-Setup.exe
#
# Layout of build\windows:
#   host\       Host (self-contained folder app with wwwroot)
#   watchdog\   TomorrowOS.Watchdog.exe (single file)
#   uninstall\  TomorrowOS.Uninstall.exe (single file)
#   payload\    host + watchdog + uninstall, exactly what Setup installs
#   setup\      Setup publish output
#   TomorrowOS-Windows-Setup.exe  the file to give to other people

$ErrorActionPreference = "Stop"

$root = $PSScriptRoot
$src = Join-Path $root "src"
$out = Join-Path $root "build\windows"
$hostOut = Join-Path $out "host"
$watchdogOut = Join-Path $out "watchdog"
$uninstallOut = Join-Path $out "uninstall"
$setupOut = Join-Path $out "setup"
$payload = Join-Path $out "payload"
$bundle = Join-Path $src "TomorrowOS.Setup\bundle\payload"

function Invoke-Dotnet {
    param([string[]]$Arguments)
    Write-Host "> dotnet $($Arguments -join ' ')"
    & dotnet @Arguments
    if ($LASTEXITCODE -ne 0) { throw "dotnet failed with exit code $LASTEXITCODE" }
}

function Reset-Folder([string]$path) {
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
    New-Item -ItemType Directory -Path $path -Force | Out-Null
}

# Stop anything running from a previous build so files are not locked.
foreach ($name in "TomorrowOS.Watchdog", "TomorrowOS.Host") {
    Get-Process -Name $name -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
}

Reset-Folder $out

Invoke-Dotnet @("publish", (Join-Path $src "TomorrowOS.Host\TomorrowOS.Host.csproj"),
    "-c", "Release", "-r", "win-x64", "--self-contained", "true", "-o", $hostOut)

# Single-file so their runtime never overwrites the Host's WPF assemblies.
Invoke-Dotnet @("publish", (Join-Path $src "TomorrowOS.Watchdog\TomorrowOS.Watchdog.csproj"),
    "-c", "Release", "-r", "win-x64", "--self-contained", "true",
    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true", "-o", $watchdogOut)

Invoke-Dotnet @("publish", (Join-Path $src "TomorrowOS.Uninstall\TomorrowOS.Uninstall.csproj"),
    "-c", "Release", "-r", "win-x64", "--self-contained", "true",
    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:EnableCompressionInSingleFile=true", "-o", $uninstallOut)

# payload = what ends up in the install folder. It must exist before Setup is published.
Reset-Folder $payload
Get-ChildItem -LiteralPath $hostOut -Force | Where-Object { $_.Extension -ne ".pdb" } |
    ForEach-Object { Copy-Item -LiteralPath $_.FullName -Destination $payload -Recurse -Force }
Get-ChildItem -LiteralPath $payload -Recurse -Filter *.pdb | Remove-Item -Force
Copy-Item (Join-Path $watchdogOut "TomorrowOS.Watchdog.exe") $payload -Force
Copy-Item (Join-Path $uninstallOut "TomorrowOS.Uninstall.exe") $payload -Force

foreach ($required in "TomorrowOS.Host.exe", "TomorrowOS.Watchdog.exe", "TomorrowOS.Uninstall.exe", "wwwroot\index.html") {
    if (-not (Test-Path -LiteralPath (Join-Path $payload $required))) { throw "payload is missing $required" }
}

Reset-Folder $bundle
Copy-Item -Path (Join-Path $payload "*") -Destination $bundle -Recurse -Force

# Remove cached output so the freshly filled bundle is always embedded.
foreach ($folder in "obj", "bin") {
    $path = Join-Path $src "TomorrowOS.Setup\$folder"
    if (Test-Path -LiteralPath $path) { Remove-Item -LiteralPath $path -Recurse -Force }
}

Invoke-Dotnet @("publish", (Join-Path $src "TomorrowOS.Setup\TomorrowOS.Setup.csproj"),
    "-c", "Release", "-r", "win-x64", "--self-contained", "true",
    "-p:PublishSingleFile=true", "-p:IncludeNativeLibrariesForSelfExtract=true",
    "-p:IncludeAllContentForSelfExtract=true", "-p:EnableCompressionInSingleFile=true", "-o", $setupOut)

$packed = Join-Path $setupOut "TomorrowOS-Windows-Setup.exe"
if (-not (Test-Path -LiteralPath $packed)) { throw "Setup exe missing after publish: $packed" }

$shareable = Join-Path $out "TomorrowOS-Windows-Setup.exe"
Copy-Item $packed $shareable -Force

$sizeMb = [math]::Round((Get-Item $shareable).Length / 1MB, 1)
if ($sizeMb -lt 40) { throw "Setup is only $sizeMb MB, the payload was probably not embedded." }

Write-Host ""
Write-Host "Build complete: $out"
Write-Host "Share this file: $shareable ($sizeMb MB)"
Write-Host 'Silent: build\windows\TomorrowOS-Windows-Setup.exe /silent /runtime "" /builtin /passcode "secret"'
