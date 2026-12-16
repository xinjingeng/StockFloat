$ErrorActionPreference = 'Stop'
$dir = $PSScriptRoot
$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$out = Join-Path $dir 'StockFloat.exe'
& $csc /nologo /target:winexe /optimize+ /utf8output /out:$out `
    /reference:System.dll `
    /reference:System.Core.dll `
    /reference:System.Drawing.dll `
    /reference:System.Windows.Forms.dll `
    (Join-Path $dir 'Program.cs') `
    (Join-Path $dir 'MemoryBooster.cs') `
    (Join-Path $dir 'QuoteService.cs') `
    (Join-Path $dir 'RecommendService.cs') `
    (Join-Path $dir 'RecommendPanel.cs') `
    (Join-Path $dir 'SimPortfolioService.cs') `
    (Join-Path $dir 'SimPortfolioPanel.cs') `
    (Join-Path $dir 'StockDetailPanel.cs') `
    (Join-Path $dir 'StockPopupForm.cs') `
    (Join-Path $dir 'FloatBallForm.cs')
if ($LASTEXITCODE -ne 0) { throw "Build failed" }
Write-Host "Built: $out ($((Get-Item $out).Length) bytes)"
