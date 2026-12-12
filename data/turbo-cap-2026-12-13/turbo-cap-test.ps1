# The turbo cap's real write: a short all-core load with turbo on, 'fanctl turbo off', the same
# load again, then 'fanctl turbo restore', which runs whatever happens. Doesn't touch the fans.
# usage: turbo-cap-test.ps1 [-LoadSeconds 12]
param([int]$LoadSeconds = 12)
$ErrorActionPreference = 'Stop'
$root = Resolve-Path (Join-Path $PSScriptRoot '..\..')
$exe = Join-Path $root 'src\FanController.Cli\bin\Debug\net10.0-windows\fanctl.exe'
$bench = Join-Path $root 'data\clock-compare-2026-12-12\cpu_bench.py'
$state = Join-Path $env:ProgramData 'FanController\turbo-cap.json'

function Boost {
    powercfg /qh SCHEME_CURRENT 54533251-82be-4824-96c1-47b60b740d00 be337238-0d82-4146-a960-4f3749d470c7 |
        Select-String 'Current (AC|DC)' | ForEach-Object { '  ' + $_.Line.Trim() }
}

function LoadAndSample($label) {
    $json = Join-Path $PSScriptRoot "bench-$label.json"
    $p = Start-Process python -ArgumentList "`"$bench`" 0 $LoadSeconds `"$json`"" -WindowStyle Hidden -PassThru
    Start-Sleep -Milliseconds 2500   # the workers spawn; the bench starts counting 2 s in
    $perf = @((Get-Counter '\Processor Information(_Total)\% Processor Performance' -SampleInterval 1 -MaxSamples ($LoadSeconds - 1)).CounterSamples.CookedValue)
    [void]$p.WaitForExit(30000)
    $work = @((Get-Content $json | ConvertFrom-Json).per_second)
    $m = $perf | Measure-Object -Average -Minimum -Maximum
    $w = ($work | Measure-Object -Average).Average / 1e6
    '{0,-9}: % Processor Performance mean {1:N0} (min {2:N0}, max {3:N0}) = about {4:N0} MHz;  work {5:N1} M/s' -f `
        $label, $m.Average, $m.Minimum, $m.Maximum, ($m.Average * 24.96), $w
}

try {
    '=== before'
    & $exe turbo
    Boost
    LoadAndSample 'turbo-on'

    '=== fanctl turbo off'
    & $exe turbo off
    Boost
    "  state file present: $(Test-Path $state)  $(if (Test-Path $state) { Get-Content $state })"
    LoadAndSample 'turbo-off'
}
finally {
    '=== fanctl turbo restore'
    & $exe turbo restore
    Boost
    "  state file present: $(Test-Path $state)"
}
