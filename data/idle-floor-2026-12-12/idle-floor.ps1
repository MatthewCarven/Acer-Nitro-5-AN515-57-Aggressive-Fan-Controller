# Can custom mode go as low as auto's idle speed? At idle: auto until it settles, then custom
# 0 / 10 / 20 % on both fans, then auto again. Restores Custom CPU 50% / GPU 40% (Matthew's
# NitroSense setting) at the end, whatever happens. Writes samples.csv beside itself.
$ErrorActionPreference = 'Stop'
$g = Get-CimInstance -Namespace root/WMI -ClassName AcerGamingFunction

function Get-U($m, $a) { [uint64](Invoke-CimMethod -InputObject $g -MethodName $m -Arguments @{gmInput=[uint32]$a}).gmOutput }
function Set-U($m, $a) {
    $status = [uint64](Invoke-CimMethod -InputObject $g -MethodName $m -Arguments @{gmInput=[uint64]$a}).gmOutput
    if ($status -ne 0) { throw ('{0}(0x{1:X}) returned status {2}' -f $m, $a, $status) }
}
function Field($v, $shift, $mask) { (([uint64]$v) -shr $shift) -band $mask }

$sw = [Diagnostics.Stopwatch]::StartNew()
$rows = [System.Collections.Generic.List[object]]::new()
function Snap($label) {
    $b = Get-U 'GetGamingFanBehavior' 9
    $r = [pscustomobject]@{
        t        = [math]::Round($sw.Elapsed.TotalSeconds, 1)
        step     = $label
        cpu_t    = Field (Get-U 'GetGamingSysInfo' 0x0101) 8 0xFF
        cpu_rpm  = Field (Get-U 'GetGamingSysInfo' 0x0201) 8 0xFFFF
        gpu_rpm  = Field (Get-U 'GetGamingSysInfo' 0x0601) 8 0xFFFF
        cpu_mode = Field $b 8 3
        gpu_mode = Field $b 14 3
        cpu_pct  = Field (Get-U 'GetGamingFanSpeed' 1) 8 0xFF
        gpu_pct  = Field (Get-U 'GetGamingFanSpeed' 4) 8 0xFF
    }
    $rows.Add($r)
    '{0,6:N1}s  {1,-11} CPU {2,3} C | modes {3}/{4} set {5}%/{6}% | rpm cpu {7,5} gpu {8,5}' -f $r.t, $label, $r.cpu_t, $r.cpu_mode, $r.gpu_mode, $r.cpu_pct, $r.gpu_pct, $r.cpu_rpm, $r.gpu_rpm
}
function Hold($label, $seconds) { 1..$seconds | ForEach-Object { Start-Sleep -Seconds 1; Snap $label } }
function Custom($pct) {
    Set-U 'SetGamingFanSpeed' (0x1 -bor ($pct -shl 8))
    Set-U 'SetGamingFanSpeed' (0x4 -bor ($pct -shl 8))
    Set-U 'SetGamingFanBehavior' 0xC30009
}

try {
    Snap 'start'
    Set-U 'SetGamingFanBehavior' 0x410009
    # Let auto settle: stop once the CPU fan has held within 60 rpm for 10 s, or after 75 s.
    $steady = 0; $last = -1000
    for ($i = 0; $i -lt 75 -and $steady -lt 10; $i++) {
        Start-Sleep -Seconds 1
        Snap 'auto' | Out-Host
        $rpm = $rows[$rows.Count - 1].cpu_rpm
        if ([math]::Abs($rpm - $last) -le 60) { $steady++ } else { $steady = 0; $last = $rpm }
    }
    Custom 0;  Hold 'custom 0%' 15
    Custom 10; Hold 'custom 10%' 12
    Custom 20; Hold 'custom 20%' 12
    Set-U 'SetGamingFanBehavior' 0x410009
    Hold 'auto again' 25
}
finally {
    Set-U 'SetGamingFanSpeed' 0x3201   # CPU 50%
    Set-U 'SetGamingFanSpeed' 0x2804   # GPU 40%
    Set-U 'SetGamingFanBehavior' 0xC30009
    Start-Sleep -Seconds 1
    Snap 'restored'
    $rows | Export-Csv -Path (Join-Path $PSScriptRoot 'samples.csv')
}
