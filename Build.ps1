param([switch]$NoRestart)
$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $dir 'StockFloat.exe'

if (-not $NoRestart) {
    Get-Process -Name 'StockFloat' -ErrorAction SilentlyContinue | Where-Object {
        try { $_.Path -eq $out } catch { $true }
    } | Stop-Process -Force -ErrorAction SilentlyContinue
    Start-Sleep -Milliseconds 250
}

& $csc /nologo /target:winexe /optimize+ /utf8output /out:$out `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Web.Extensions.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    (Join-Path $dir 'Program.cs') `
    (Join-Path $dir 'MemoryBooster.cs') `
    (Join-Path $dir 'QuoteService.cs') `
    (Join-Path $dir 'StrategyBrain.cs') `
    (Join-Path $dir 'HotLists.cs') `
    (Join-Path $dir 'RecommendService.cs') `
    (Join-Path $dir 'RecommendPanel.cs') `
    (Join-Path $dir 'SimPortfolioService.cs') `
    (Join-Path $dir 'SimPortfolioPanel.cs') `
    (Join-Path $dir 'StockDetailPanel.cs') `
    (Join-Path $dir 'StockPopupForm.cs') `
    (Join-Path $dir 'FloatBallForm.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built: $out ($((Get-Item $out).Length) bytes)"

if (-not $NoRestart) {
    $null = Invoke-CimMethod -ClassName Win32_Process -MethodName Create -Arguments @{
        CommandLine = ('"' + $out + '"')
        CurrentDirectory = $dir
    }
    Write-Host "Restarted: $out"
}
