param([Parameter(Mandatory)][string]$OutDir, [int]$LoadSeconds = 60)
$ErrorActionPreference = 'Stop'
$fanctl = Join-Path $PSScriptRoot '..\..\src\FanController.Cli\bin\Debug\net10.0-windows\fanctl.exe'
$bench = Join-Path $PSScriptRoot 'cpu_bench.py'
New-Item -ItemType Directory -Force $OutDir | Out-Null

$g = Get-CimInstance -Namespace root/WMI -ClassName AcerGamingFunction
function Get-U($m, $a) { [uint64](Invoke-CimMethod -InputObject $g -MethodName $m -Arguments @{gmInput=[uint32]$a}).gmOutput }
function Field($v, $shift, $mask) { (([uint64]$v) -shr $shift) -band $mask }
function CpuTemp { Field (Get-U 'GetGamingSysInfo' 0x0101) 8 0xFF }

$counters = '\Processor Information(_Total)\% Processor Performance', '\Processor Information(_Total)\% Processor Utility'
$rows = [System.Collections.Generic.List[object]]::new()

function Sample($phase, $seconds) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        $c = (Get-Counter -Counter $counters -SampleInterval 1 -MaxSamples 1).CounterSamples
        $b = Get-U 'GetGamingFanBehavior' 9
        $rows.Add([pscustomobject]@{
            phase    = $phase
            unix     = [DateTimeOffset]::Now.ToUnixTimeMilliseconds() / 1000.0
            perf     = [math]::Round(($c | Where-Object Path -like '*processor performance').CookedValue, 1)
            utility  = [math]::Round(($c | Where-Object Path -like '*processor utility').CookedValue, 1)
            cpu_t    = CpuTemp
            cpu_rpm  = Field (Get-U 'GetGamingSysInfo' 0x0201) 8 0xFFFF
            gpu_rpm  = Field (Get-U 'GetGamingSysInfo' 0x0601) 8 0xFFFF
            cpu_mode = Field $b 8 3
            gpu_mode = Field $b 14 3
        })
    }
}

function CoolDown($label) {
    $start = Get-Date; $ok = 0; $t = 0
    while ($ok -lt 5 -and ((Get-Date) - $start).TotalSeconds -lt 150) {
        Start-Sleep -Seconds 1
        $t = CpuTemp
        if ($t -le 66) { $ok++ } else { $ok = 0 }
    }
    '{0:HH:mm:ss} cool-down before {1}: {2:N0} s, CPU {3} C' -f (Get-Date), $label, ((Get-Date) - $start).TotalSeconds, $t
}

function LoadPhase($phase) {
    $json = Join-Path $OutDir "bench-$phase.json"
    $p = Start-Process python -ArgumentList "`"$bench`" 3 $LoadSeconds `"$json`"" -WindowStyle Hidden -PassThru
    '{0:HH:mm:ss} {1}: load starting' -f (Get-Date), $phase
    Sample $phase ($LoadSeconds + 8)
    [void]$p.WaitForExit(30000)
    '{0:HH:mm:ss} {1}: done, bench exit {2}' -f (Get-Date), $phase, $p.ExitCode
}

$fc = $null
try {
    & $fanctl auto
    CoolDown 'A1'
    LoadPhase 'A1-auto'

    CoolDown 'B'
    $fc = Start-Process $fanctl -ArgumentList "run --seconds $($LoadSeconds + 20)" -WindowStyle Hidden -PassThru `
        -RedirectStandardOutput (Join-Path $OutDir 'fanctl-B.log') -RedirectStandardError (Join-Path $OutDir 'fanctl-B.err')
    Start-Sleep -Seconds 7   # fanctl's warm-up (5 readings) finishes before the load
    LoadPhase 'B-fanctl'
    [void]$fc.WaitForExit(60000)
    '{0:HH:mm:ss} fanctl exited: {1} (exit {2})' -f (Get-Date), $fc.HasExited, $fc.ExitCode

    CoolDown 'A2'
    LoadPhase 'A2-auto'
}
finally {
    if ($fc -and -not $fc.HasExited) { [void]$fc.WaitForExit(90000) }
    $rows | Export-Csv -Path (Join-Path $OutDir 'samples.csv')
    # Put back Matthew's NitroSense setting: Custom, CPU 50%, GPU 40%.
    & $fanctl set cpu 50
    & $fanctl set gpu 40
    & $fanctl status
}
