# Run after Build.ps1. No network calls, portfolio files or running instance needed.
$ErrorActionPreference = 'Stop'
$null = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'StockFloat.exe'))
$flags = [Reflection.BindingFlags]'NonPublic,Static'
$minute = [StockFloat.QuoteService].GetMethod('LoadMinutes', $flags)
$daily = [StockFloat.QuoteService].GetMethod('LoadDailyBars', $flags)
$symbol = 'sz002467'

$primary = [Func[string,string]]{
    param($url)
    if (!$url.Contains('gtimg')) { throw 'Unexpected fallback' }
    return '{"data":{"sz002467":{"data":{"date":"20261218","data":["0930 10 105 105000","0931 11 145 149000"]}}}}'
}
$rows = $minute.Invoke($null, @($symbol, $primary))
if ($rows.Count -ne 2 -or $rows[1].Volume -ne 40 -or $rows[1].Date -ne '2026-12-18' -or $rows[1].Time -ne '09:31') {
    throw 'Cumulative volume or timestamp mismatch'
}
$fallback = [Func[string,string]]{
    param($url)
    if ($url.Contains('gtimg')) { return '<html>501</html>' }
    return '{"data":{"market":0,"code":"002467","trends":["2026-12-18 09:30,10,10,10,10,105,105000,10","2026-12-18 09:31,10,11,11,10,40,44000,10.276"]}}'
}
$rows = $minute.Invoke($null, @($symbol, $fallback))
if ($rows.Count -ne 2 -or $rows[1].Volume -ne 40 -or $rows[1].Price -ne 11 -or $rows[1].AvgPrice -ne 10.276) {
    throw 'Fallback minute volume or prices mismatch'
}
if ($minute.Invoke($null,@('sh002467',$fallback)).Count) { throw 'Wrong exchange accepted' }
$offline = [Func[string,string]]{ param($url) return '' }
if ($minute.Invoke($null,@($symbol,$offline)).Count -or $daily.Invoke($null,@($symbol,60,$offline)).Count) {
    throw 'Offline request must return empty data'
}
$dailyFeed = [Func[string,string]]{
    param($url)
    if ($url.Contains('eastmoney')) { return '{"data":null}' }
    return '{"data":{"sz002467":{"qfqday":[["2026-12-17",6,7,8,5,10],["2026-12-16",5,6,7,4,8],["2026-12-18",8,9,10,7,15]]}}}'
}
$bars = $daily.Invoke($null,@($symbol,2,$dailyFeed))
if ($bars.Count -ne 2 -or $bars[0].Date -ne '2026-12-17' -or $bars[1].Close -ne 9) {
    throw 'Daily fallback ordering or range mismatch'
}
Write-Output 'Chart feed tests passed'

$book = [StockFloat.QuoteService].Assembly.GetType('StockFloat.OrderBookCanvas')
$amount = $book.GetMethod('AmountText',$flags)
function Assert-OrderAmount([double]$price,[long]$lots,[int]$size,[bool]$exactYuan,[string]$expected) {
    $actual = $amount.Invoke($null,@($price,$lots,$size,$exactYuan))
    if ($actual -ne $expected) {throw "Order amount mismatch: $actual vs $expected"}
}
Assert-OrderAmount 7.52 1711 100 $true '1,286,672'
Assert-OrderAmount 7.53 245 100 $true '184,485'
Assert-OrderAmount 11.59 230697 100 $true '267,377,823'
Assert-OrderAmount 4.071 148265 100 $true '60,358,681.5'
Assert-OrderAmount 4.071 148265 100 $false '0.6036'
Assert-OrderAmount 11.59 230697 100 $false '2.6738'
Assert-OrderAmount 7.53 245 100 $false '0.001845'
Assert-OrderAmount 7.53 1 100 $false '0.00000753'
Assert-OrderAmount 10 100000 100 $false '1.0000'
Assert-OrderAmount 0 0 100 $false '—'
Assert-OrderAmount 0 120 100 $true '—'
Assert-OrderAmount 21.01 0 100 $true '—'
Assert-OrderAmount 21.01 1 0 $true '—'
Write-Output 'Order book checks passed'
