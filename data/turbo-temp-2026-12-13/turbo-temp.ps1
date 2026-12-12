# How much cooler does a sustained all-core load run with turbo off? Three runs from a cool start:
# turbo on, turbo off ('fanctl turbo off'), turbo on again (the drift check). Whatever fanctl is
# running keeps driving the fans; this script only switches turbo, and puts it back whatever happens.
# usage: turbo-temp.ps1 [-LoadSeconds 180]; then: python analyse_turbo_temp.py <this folder>
param([int]$LoadSeconds = 180)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$exe = Join-Path $root 'src\FanController.Cli\bin\Debug\net10.0-windows\fanctl.exe'
$bench = Join-Path $root 'data\clock-compare-2026-12-12\cpu_bench.py'

$g = Get-CimInstance -Namespace root/WMI -ClassName AcerGamingFunction
function Get-U($m, $a) { [uint64](Invoke-CimMethod -InputObject $g -MethodName $m -Arguments @{gmInput=[uint32]$a}).gmOutput }
function Field($v, $shift, $mask) { (([uint64]$v) -shr $shift) -band $mask }
function CpuTemp { Field (Get-U 'GetGamingSysInfo' 0x0101) 8 0xFF }

$rows = [System.Collections.Generic.List[object]]::new()
function Sample($phase, $seconds) {
    $end = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $end) {
        $c = (Get-Counter '\Processor Information(_Total)\% Processor Performance' -SampleInterval 1 -MaxSamples 1).CounterSamples
        $b = Get-U 'GetGamingFanBehavior' 9
        $rows.Add([pscustomobject]@{
            phase    = $phase
            unix     = [DateTimeOffset]::Now.ToUnixTimeMilliseconds() / 1000.0
            perf     = [math]::Round($c[0].CookedValue, 1)
            cpu_t    = CpuTemp
            sys_t    = Field (Get-U 'GetGamingSysInfo' 0x0301) 8 0xFF
            cpu_rpm  = Field (Get-U 'GetGamingSysInfo' 0x0201) 8 0xFFFF
            gpu_rpm  = Field (Get-U 'GetGamingSysInfo' 0x0601) 8 0xFFFF
            cpu_mode = Field $b 8 3
            cpu_pct  = Field (Get-U 'GetGamingFanSpeed' 1) 8 0xFF
            gpu_mode = Field $b 14 3
            gpu_pct  = Field (Get-U 'GetGamingFanSpeed' 4) 8 0xFF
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
    $json = Join-Path $PSScriptRoot "bench-$phase.json"
    $p = Start-Process python -ArgumentList "`"$bench`" 3 $LoadSeconds `"$json`"" -WindowStyle Hidden -PassThru
    '{0:HH:mm:ss} {1}: load starting ({2} s)' -f (Get-Date), $phase, $LoadSeconds
    Sample $phase ($LoadSeconds + 8)
    [void]$p.WaitForExit(30000)
    '{0:HH:mm:ss} {1}: done, bench exit {2}' -f (Get-Date), $phase, $p.ExitCode
}

try {
    & $exe turbo
    CoolDown 'A1'
    LoadPhase 'A1-turbo-on'

    CoolDown 'B'
    & $exe turbo off
    LoadPhase 'B-turbo-off'
    & $exe turbo restore

    CoolDown 'A2'
    LoadPhase 'A2-turbo-on'
}
finally {
    & $exe turbo restore   # says "nothing to restore" if it already was
    & $exe turbo
    $rows | Export-Csv -Path (Join-Path $PSScriptRoot 'samples.csv')
}
