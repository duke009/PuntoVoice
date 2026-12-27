param(
    [string]$ModelDir = "C:\Users\Duke\AppData\Local\Temp\opencode\text-models",
    [int]$ChunkMB = 8,
    [int]$Workers = 12
)
$ErrorActionPreference = "Stop"
$log = Join-Path $ModelDir "download-1.5b.log"
function Log($m) { $line = "[{0:HH:mm:ss}] {1}" -f (Get-Date), $m; Add-Content -LiteralPath $log -Value $line -Encoding UTF8; Write-Host $line }

New-Item -ItemType Directory -Force -Path $ModelDir | Out-Null
$models = @(
    @{ Name = "RU15"; File = "Vikhr-Qwen-2.5-1.5b-Instruct-Q4_K_M.gguf"; Size = 985700992; Url = "https://www.modelscope.cn/api/v1/models/Vikhrmodels/Vikhr-Qwen-2.5-1.5B-Instruct-GGUF/repo?Revision=master&FilePath=Vikhr-Qwen-2.5-1.5b-Instruct-Q4_K_M.gguf" },
    @{ Name = "EN15"; File = "qwen2.5-1.5b-instruct-q4_k_m.gguf"; Size = 1117320736; Url = "https://www.modelscope.cn/api/v1/models/Qwen/Qwen2.5-1.5B-Instruct-GGUF/repo?Revision=master&FilePath=qwen2.5-1.5b-instruct-q4_k_m.gguf" }
)
foreach ($m in $models) {
    $target = Join-Path $ModelDir $m.File
    if ((Test-Path -LiteralPath $target) -and ((Get-Item -LiteralPath $target).Length -eq $m.Size)) {
        Log "$($m.Name) already downloaded ($($m.Size) bytes)"
        continue
    }
    $chunkDir = Join-Path $ModelDir ("chunks_" + $m.Name)
    if (Test-Path -LiteralPath $chunkDir) { Remove-Item -LiteralPath $chunkDir -Recurse -Force }
    New-Item -ItemType Directory -Force -Path $chunkDir | Out-Null
    $chunkBytes = $ChunkMB * 1MB
    $totalChunks = [Math]::Ceiling($m.Size / $chunkBytes)
    Log "$($m.Name): downloading $($m.Size) bytes in $totalChunks chunks with $Workers workers"
    $next = 0
    $running = @()
    $failed = @()
    $sw = [System.Diagnostics.Stopwatch]::StartNew()
    while ($next -lt $totalChunks -or $running.Count -gt 0) {
        while ($next -lt $totalChunks -and $running.Count -lt $Workers) {
            $idx = $next
            $next++
            $start = [int64]$idx * $chunkBytes
            $end = [Math]::Min($m.Size - 1, $start + $chunkBytes - 1)
            $out = Join-Path $chunkDir ("{0:D4}.part" -f $idx)
            $args = @("-4", "-L", "--retry", "5", "--retry-delay", "2", "--max-time", "240", "--range", "$start-$end", "-sS", "-o", $out, $m.Url)
            $p = Start-Process -FilePath "curl.exe" -ArgumentList $args -WindowStyle Hidden -PassThru
            $running += [pscustomobject]@{ Process = $p; Index = $idx; File = $out; Expected = ($end - $start + 1) }
        }
        Start-Sleep -Milliseconds 300
        foreach ($item in @($running)) {
            if ($item.Process.HasExited) {
                $running = @($running | Where-Object { $_.Index -ne $item.Index })
                $len = if (Test-Path -LiteralPath $item.File) { (Get-Item -LiteralPath $item.File).Length } else { 0 }
                if ($item.Process.ExitCode -eq 0 -and $len -eq $item.Expected) {
                    if (($item.Index % 8) -eq 0) { Log "$($m.Name): chunk $($item.Index + 1)/$totalChunks ok, elapsed $([Math]::Round($sw.Elapsed.TotalSeconds))s" }
                } else {
                    Log "$($m.Name): chunk $($item.Index) FAILED exit=$($item.Process.ExitCode) len=$len expected=$($item.Expected)"
                    $failed += $item
                }
            }
        }
        if ($failed.Count -gt 0) {
            foreach ($f in $failed) {
                $start = [int64]$f.Index * $chunkBytes
                $end = [Math]::Min($m.Size - 1, $start + $chunkBytes - 1)
                $args = @("-4", "-L", "--retry", "5", "--retry-delay", "2", "--max-time", "240", "--range", "$start-$end", "-sS", "-o", $f.File, $m.Url)
                $p = Start-Process -FilePath "curl.exe" -ArgumentList $args -WindowStyle Hidden -PassThru
                $running += [pscustomobject]@{ Process = $p; Index = $f.Index; File = $f.File; Expected = $f.Expected }
            }
            $failed = @()
        }
    }
    # concatenate in order
    $tmpTarget = $target + ".assembling"
    if (Test-Path -LiteralPath $tmpTarget) { Remove-Item -LiteralPath $tmpTarget -Force }
    $outStream = [System.IO.File]::Open($tmpTarget, [System.IO.FileMode]::Create, [System.IO.FileAccess]::Write)
    try {
        for ($i = 0; $i -lt $totalChunks; $i++) {
            $part = Join-Path $chunkDir ("{0:D4}.part" -f $i)
            $inStream = [System.IO.File]::OpenRead($part)
            try { $inStream.CopyTo($outStream) } finally { $inStream.Dispose() }
        }
    } finally { $outStream.Dispose() }
    if ((Get-Item -LiteralPath $tmpTarget).Length -ne $m.Size) { throw "$($m.Name): assembled size mismatch" }
    if (Test-Path -LiteralPath $target) { Remove-Item -LiteralPath $target -Force }
    Move-Item -LiteralPath $tmpTarget -Destination $target -Force
    Remove-Item -LiteralPath $chunkDir -Recurse -Force
    Log "$($m.Name): DONE in $([Math]::Round($sw.Elapsed.TotalSeconds))s: $target"
}
Log "ALL DONE"

