param(
    [string] $ProcessName = "Shijian",
    [int] $ProcessId = 0,
    [int] $Seconds = 6,
    [switch] $SkipGpu
)

$process = if ($ProcessId -gt 0) {
    Get-Process -Id $ProcessId -ErrorAction SilentlyContinue
} else {
    Get-Process $ProcessName -ErrorAction SilentlyContinue | Sort-Object StartTime -Descending | Select-Object -First 1
}
if (-not $process) { Write-Error "process not found"; exit 1 }

function Get-GpuPercent([int] $processId) {
    try {
        $sample = Get-Counter '\GPU Engine(*)\Utilization Percentage' -MaxSamples 1 -ErrorAction Stop
        $sum = ($sample.CounterSamples | Where-Object { $_.InstanceName -like "*pid_${processId}_*" } |
            Measure-Object -Property CookedValue -Sum).Sum
        if ($null -eq $sum) { return 0 }
        return [math]::Round([double]$sum, 1)
    }
    catch {
        return -1
    }
}

# Get-Counter alone can take seconds, so it is sampled once and the wall clock is
# measured explicitly; dividing by the requested seconds would inflate the CPU number.
$gpu = if (!$SkipGpu) { Get-GpuPercent $process.Id }

$process.Refresh()
$cpuStart = $process.TotalProcessorTime.TotalMilliseconds
$watch = [System.Diagnostics.Stopwatch]::StartNew()
Start-Sleep -Seconds $Seconds
$watch.Stop()
$process.Refresh()
if ($process.HasExited) { Write-Warning "Process exited before the end of the sample"; return }
$cpuEnd = $process.TotalProcessorTime.TotalMilliseconds
$sample = Get-CimInstance Win32_PerfRawData_PerfProc_Process -Filter "IDProcess=$($process.Id)"

$elapsedMs = [math]::Max(1, $watch.Elapsed.TotalMilliseconds)
$cores = [Environment]::ProcessorCount

[pscustomobject]@{
    Process           = $process.ProcessName
    Pid               = $process.Id
    WallMs            = [math]::Round($elapsedMs, 0)
    CpuMs             = [math]::Round($cpuEnd - $cpuStart, 0)
    CpuOneCorePercent = [math]::Round(($cpuEnd - $cpuStart) / $elapsedMs * 100, 2)
    CpuAllCoresPercent = [math]::Round(($cpuEnd - $cpuStart) / $elapsedMs * 100 / $cores, 2)
    GpuPercent        = $gpu
    WorkingSetMB      = [math]::Round($process.WorkingSet64 / 1MB, 1)
    PrivateWorkingSetMB = if ($sample) { [math]::Round($sample.WorkingSetPrivate / 1MB, 2) }
    PrivateMB         = [math]::Round($process.PrivateMemorySize64 / 1MB, 1)
    Handles           = $process.HandleCount
    Threads           = $process.Threads.Count
}
