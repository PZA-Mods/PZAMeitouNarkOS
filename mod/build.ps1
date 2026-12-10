# PZA's NarkOS for Meitou: build the code mod and stage its install folder. Author: PZA. Licence: GPLv3 or later.
#
#   .\build.ps1            build Release, stage out\PZANarkOS\ (PZANarkOS.Meitou.dll, meitou.json, PZANarkOS.mod, programs\, sounds\, pictures\)
#   .\build.ps1 -Check     also run tools\check on the staged folder: Meitou's own code-mod checks, the CRT fragment through Meitou's own shader
#                          compiler (both row orders), the font and the screen pack, the boot storyboard. On a copy of the .NET 11 runtime
#                          inside the Meitou release; it never starts the game.
#   .\build.ps1 -Fuzz      also run the fuzz harness (tests\fuzz); -Check runs it too
#   -MeitouDir <dir>       the unpacked Meitou release the mod is built against (default: MeitouDir in mod\local.props, git-ignored)
#   -RunOn <dir>           run the -Check on ANOTHER Meitou release's runtime and assemblies
#
# It installs nothing. out\ is git-ignored. Needs MeitouMoonscript's own build (..\..\MeitouMoonSharp\mod\out\MeitouMoonscript, or -p:MoonscriptDir).
param(
    [switch]$Check,
    [switch]$Fuzz,
    [string]$MeitouDir = "",
    [string]$RunOn = ""
)
$ErrorActionPreference = "Stop"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$localProps = Join-Path $here "local.props"
if ($MeitouDir -eq "" -and (Test-Path $localProps)) { $MeitouDir = ([xml](Get-Content $localProps -Raw)).Project.PropertyGroup.MeitouDir }
if (-not $MeitouDir) { throw "Set -MeitouDir <unpacked Meitou release> or create mod\local.props (see the comment in the csproj)" }
$MeitouDir = [System.IO.Path]::GetFullPath($MeitouDir)
if (-not (Test-Path (Join-Path $MeitouDir "MeitouClient.dll"))) { throw "MeitouClient.dll not found in $MeitouDir" }

& dotnet build (Join-Path $here "PZANarkOS.Meitou.csproj") -c Release -nologo "-p:MeitouDir=$MeitouDir"
if ($LASTEXITCODE -ne 0) { throw "dotnet build failed ($LASTEXITCODE)" }

$bin = Get-ChildItem (Join-Path $here "bin\Release") -Directory | Sort-Object LastWriteTime -Descending | Select-Object -First 1
$stage = Join-Path $here "out\PZANarkOS"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }   # our own build output (git-ignored), remade each build
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item (Join-Path $bin.FullName "PZANarkOS.Meitou.dll") $stage -Force
$doomDll = Join-Path $here "ManagedDoom.Core\bin\Release\net11.0\ManagedDoom.Core.dll"
if (Test-Path $doomDll) { Copy-Item $doomDll $stage -Force }
Copy-Item (Join-Path $here "meitou.json") $stage -Force
foreach ($d in "programs", "sounds", "ui", "meshes", "pictures", "models", "wads") {
    if (Test-Path (Join-Path $here $d)) {
        New-Item -ItemType Directory -Force (Join-Path $stage $d) | Out-Null
        Copy-Item (Join-Path $here "$d\*") (Join-Path $stage $d) -Force
    }
}
if (Test-Path (Join-Path $here "assets")) {
    Copy-Item (Join-Path $here "assets") (Join-Path $stage "assets") -Recurse -Force
}
if (Test-Path (Join-Path $here "lang")) {
    New-Item -ItemType Directory -Force (Join-Path $stage "lang") | Out-Null
    Copy-Item (Join-Path $here "lang\meitou.*.txt") (Join-Path $stage "lang") -Force -ErrorAction SilentlyContinue
}

# the data mod: PZANarkOS.mod, written by the workspace kmod tool ("kmod narkos <gamedata.base> <rebirth.mod> <out>") and committed: the
# buildable terminal, its part and material, the Old-World Computing research. Its files sit in meshes\ (tools\art\make_terminal.py).
Copy-Item (Join-Path $here "PZANarkOS.mod") $stage -Force

Write-Host "staged $stage :"
Get-ChildItem $stage -Recurse -File | ForEach-Object { Write-Host ("  {0,-28} {1,8} bytes" -f $_.FullName.Substring($stage.Length + 1), $_.Length) }

if ($Check) {
    $runDir = if ($RunOn -ne "") { [System.IO.Path]::GetFullPath($RunOn) } else { $MeitouDir }
    if (-not (Test-Path (Join-Path $runDir "MeitouClient.dll"))) { throw "MeitouClient.dll not found in $runDir" }
    Write-Host "check: the mod built against $MeitouDir, run on $runDir"
    $rt = Join-Path $here ("out\checkrt\" + (Split-Path $runDir -Leaf))
    $stamp = Join-Path $rt "meitou-dir.txt"
    if (-not (Test-Path $stamp) -or (Get-Content $stamp -Raw).Trim() -ne $runDir) {
        New-Item -ItemType Directory -Force $rt | Out-Null
        foreach ($p in "*.dll", "*.so") { Copy-Item (Join-Path $runDir $p) $rt -Force -ErrorAction SilentlyContinue }
        Set-Content -Path $stamp -Value $runDir -Encoding ascii
    }
    $stagedDll = Join-Path $stage "PZANarkOS.Meitou.dll"
    $moonDll = [System.IO.Path]::GetFullPath((Join-Path $here "..\..\MeitouMoonSharp\mod\out\MeitouMoonscript\MeitouMoonscript.dll"))
    Copy-Item $moonDll $rt -Force
    Copy-Item (Join-Path (Split-Path $moonDll) "MoonSharp.Interpreter.dll") $rt -Force
    & dotnet build (Join-Path $here "tools\check\check.csproj") -c Release -nologo "-p:MeitouDir=$runDir" "-p:ModDll=$stagedDll" "-p:MoonscriptDll=$moonDll" -o (Join-Path $here "out\checkbin")
    if ($LASTEXITCODE -ne 0) { throw "check tool build failed ($LASTEXITCODE)" }
    Copy-Item (Join-Path $here "out\checkbin\check.dll") $rt -Force
    Copy-Item $stagedDll $rt -Force
    if (Test-Path (Join-Path $stage "ManagedDoom.Core.dll")) { Copy-Item (Join-Path $stage "ManagedDoom.Core.dll") $rt -Force }
    $cfg = '{ "runtimeOptions": { "tfm": "net11.0", "includedFrameworks": [ { "name": "Microsoft.NETCore.App", "version": "11.0.0" } ] } }'
    Set-Content -Path (Join-Path $rt "check.runtimeconfig.json") -Value $cfg -Encoding ascii
    Push-Location $rt
    try { & dotnet exec --runtimeconfig check.runtimeconfig.json check.dll $stage } finally { Pop-Location }
    if ($LASTEXITCODE -ne 0) { throw "check FAILED ($LASTEXITCODE)" }
}

# the fuzz harness (tests\fuzz, PZA's Meitou UI fuzz kit): -Fuzz runs it, and so does every -Check (a release also needs the mutation check,
# PZAMeitouUi\fuzz\mutate.py). It never starts the game.
if ($Fuzz -or $Check) {
    $fuzzRunner = Join-Path $here "..\..\PZAMeitouUi\fuzz\run_fuzz.ps1"
    & powershell -NoProfile -ExecutionPolicy Bypass -File $fuzzRunner -Repo (Join-Path $here "..") -MeitouDir $MeitouDir
    if ($LASTEXITCODE -ne 0) { throw "fuzz FAILED ($LASTEXITCODE): report in tests\out\fuzz\fuzz-report.txt" }
}
