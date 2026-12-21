param([int]$SoakSeconds=0,[switch]$Stage)
$ErrorActionPreference = 'Stop'
Set-Location -LiteralPath $PSScriptRoot
$exe = Join-Path $PSScriptRoot $(if ($Stage) { 'build\BuddyPair.next.exe' } else { 'build\BuddyPair.exe' })
$compiler = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
& $compiler /nologo /codepage:65001 /optimize+ /target:exe /win32manifest:BuddyPair.manifest /main:AppearanceTests /out:build\AppearanceTests.exe /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll BuddyPair.cs Router.cs Appearance.cs DeviceLook.cs Characters.cs PairSetup.cs AppearanceTests.cs
if ($LASTEXITCODE) { throw 'Appearance tests did not compile' }
Copy-Item -LiteralPath "$exe.config" -Destination 'build\AppearanceTests.exe.config' -Force
& .\build\AppearanceTests.exe
if ($LASTEXITCODE) { throw 'Appearance tests failed' }
function Read-PairStatus([int]$Port) {
    Invoke-RestMethod -Uri "http://127.0.0.1:$Port/v1/status" -TimeoutSec 3
}
function Send-PairTest($Agent, $Event, $Expected = 202) {
    $body = @{session_id="pair-test-$Agent";hook_event_name=$Event;has_transcript=$true} | ConvertTo-Json -Compress
    $reply = Invoke-WebRequest -Uri "http://127.0.0.1:17331/v1/$Agent-hooks" -Method Post -Body $body -ContentType 'application/json' -TimeoutSec 3 -SkipHttpErrorCheck
    if ($reply.StatusCode -ne $Expected) { throw "$Agent $Event expected $Expected, received $($reply.StatusCode)" }
}
function Wait-PairReady {
    for ($i=0; $i -lt 25; $i++) {
        try {
            $s = Read-PairStatus 17331
            if ($s.claude.ready -and $s.codex.ready -and $s.claude.serial -eq 'F00000000001' -and $s.codex.serial -eq 'F00000000002') { return }
        } catch { }
        Start-Sleep -Milliseconds 400
    }
    throw 'Test daemons unavailable'
}
$p = Start-Process -FilePath $exe -ArgumentList '--test' -PassThru -WindowStyle Hidden
try {
    Wait-PairReady
    if ($p.HasExited) { throw 'Another test instance is already running' }
    Send-PairTest claude UserPromptSubmit
    $a = Read-PairStatus 17332
    $b = Read-PairStatus 17333
    # The service saves each agent's last hook time across test runs.
    if (!$a.hooks.claude -or $a.hooks.codex -or $b.activities -or $b.hooks.claude) { throw 'Claude isolation failed' }
    Send-PairTest codex UserPromptSubmit
    $a = Read-PairStatus 17332
    $b = Read-PairStatus 17333
    if (!$b.hooks.codex -or $a.hooks.codex -or $b.hooks.claude) { throw 'Codex isolation failed' }
    if (!$a.activities -or !$b.activities) { throw 'Missing task cards' }
    "Task cards and split routing passed"
    Send-PairTest claude SessionEnd
    Send-PairTest codex SessionEnd
    Send-PairTest agent SessionStart 404
    Send-PairTest claude SessionStart
    $p.Refresh()
    $before = $p.WorkingSet64
    1..150 | ForEach-Object { Send-PairTest codex SessionStart; Send-PairTest claude SessionStart }
    $p.Refresh()
    "300 hooks passed. Tray working set $([int]($before/1MB)) to $([int]($p.WorkingSet64/1MB)) MB"
    function Set-TestMute([int]$Port, [bool]$Value) {
        $body = @{muted=$Value} | ConvertTo-Json -Compress
        $reply = Invoke-RestMethod "http://127.0.0.1:$Port/v1/alerts/mute" -Method Post -Body $body -ContentType 'application/json' -TimeoutSec 3
        if($reply.muted -ne $Value){throw 'Unexpected mute response'}
    }
    Set-TestMute 17332 $false
    Set-TestMute 17333 $true
    if ((Read-PairStatus 17332).config.mute_alerts -or !(Read-PairStatus 17333).config.mute_alerts) {throw 'Mute isolation failed'}
    # Hook timestamps are persisted at most once per minute.
    $lastCodex = (Get-Content -Raw -LiteralPath 'test-state/Codex-F00000000002/VibeBuddy/hooks-seen.json' | ConvertFrom-Json).codex
    if (!$lastCodex) { throw 'Missing saved hook timestamp' }
    $response = Invoke-WebRequest -Method Post -Uri 'http://127.0.0.1:17333/v1/daemon/restart' -TimeoutSec 3 -SkipHttpErrorCheck
    if ($response.StatusCode -notin 200,202) { throw 'Restart request failed' }
    Start-Sleep -Milliseconds 650
    Send-PairTest claude SessionStart
    Send-PairTest codex SessionStart 503
    if ((Read-PairStatus 17332).hooks.codex) { throw 'Rerouted during downtime' }
    Wait-PairReady
    $restarted = Read-PairStatus 17333
    if ($restarted.hooks.codex -ne $lastCodex -or $restarted.hooks.claude -or $restarted.activities) { throw 'Unexpected hook state after restart' }
    if (!(Read-PairStatus 17333).config.mute_alerts) {throw 'Mute was lost after restart'}
    Set-TestMute 17333 $false
    if ((Read-PairStatus 17333).config.mute_alerts) {throw 'Unmute failed'}
    'Mute isolation, persistence and unmute passed'
    Send-PairTest codex UserPromptSubmit
    if ((Read-PairStatus 17332).hooks.codex -or !(Read-PairStatus 17333).activities) { throw 'Restart isolation failed' }
    Send-PairTest codex SessionEnd
    'Service restart passed'
    for ($i=0; $i -le $SoakSeconds; $i+=10) {
        if ($i) { Start-Sleep -Seconds 10 }
        $s = Read-PairStatus 17331
        if (!$s.claude.ready -or !$s.codex.ready) { throw 'Lost service during soak' }
        $p.Refresh()
        $total = [int]($p.WorkingSet64/1MB) + $s.claude.memoryMB + $s.codex.memoryMB
        "After $i seconds, combined working set about $total MB"
    }
} finally {
    if (!$p.HasExited) {
        Start-Process -FilePath $exe -ArgumentList '--test','--quit' -WindowStyle Hidden -Wait
        if (!$p.WaitForExit(5000)) { throw 'Test app did not exit' }
    }
}
