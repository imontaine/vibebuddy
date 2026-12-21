param([switch]$Stage, [switch]$WithService)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
New-Item -ItemType Directory -Force -Path build | Out-Null
if ($WithService) {
    $manifest = Join-Path $PSScriptRoot '..\..\Cargo.toml'
    $target = Join-Path $PSScriptRoot 'build\cargo'
    & cargo build --locked --release -p vibebuddyd --manifest-path $manifest --target-dir $target
    if ($LASTEXITCODE) { throw 'Service build failed' }
    Copy-Item -LiteralPath (Join-Path $target 'release\vibebuddyd.exe') -Destination 'build\BuddyPair.Service.exe' -Force
}
$output = if ($Stage) { 'build\BuddyPair.next.exe' } else { 'build\BuddyPair.exe' }
$sources = @('BuddyPair.cs','Router.cs','Appearance.cs','DeviceLook.cs','Characters.cs','PairSetup.cs')
& $compiler /nologo /codepage:65001 /optimize+ /target:winexe /win32manifest:BuddyPair.manifest "/out:$output" /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll @sources
if ($LASTEXITCODE) { throw 'Compilation failed' }
Copy-Item -LiteralPath BuddyPair.exe.config -Destination "$output.config" -Force
