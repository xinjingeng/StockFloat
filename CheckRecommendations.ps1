# Offline regression checks for the recommendation panel. Run after Build.ps1.
$ErrorActionPreference = 'Stop'
$null = [Reflection.Assembly]::LoadFrom((Join-Path $PSScriptRoot 'StockFloat.exe'))
$flags = [Reflection.BindingFlags]'Static,NonPublic'
$review = [StockFloat.RecommendService].GetMethod('ReviewCandidate',$flags)
$evaluate = [StockFloat.RecommendService].GetMethod('EvaluateTechnicals',$flags)
$bars = [Collections.Generic.List[StockFloat.KLineBar]]::new()
for ($i = 0; $i -lt 21; ++$i) {
    $b = [StockFloat.KLineBar]::new()
    $b.Date = [DateTime]::Today.AddDays($i-20).ToString('yyyy-MM-dd')
    $b.Open = $b.Low = $b.Close = 10
    $b.High = 10.5
    $bars.Add($b)
}
$sp = [StockFloat.StrategyParams]::new()
$x = [StockFloat.RecommendItem]::new()
$x.Open = $x.Low = $x.PrevClose = 10
$x.Price = 10.4
$x.High = 10.6
$x.Percent = 4
$x.VolumeRatio = 2
$x.AmountWan = 51000
$x.TurnoverRate = 7
$x.FloatCapYi = 130
$x.InstFlow = [StockFloat.InstitutionalFlowInfo]::new()
$x.InstFlow.HasFlowData = $true
$x.InstFlow.BuyProb = 75
$x.InstFlow.MainNetWan = 500
function Read-CandidateField($key) {
    return $x.GetType().GetField($key,[Reflection.BindingFlags]'NonPublic,Instance').GetValue($x)
}
function Test-PanelCandidate {
    $evaluate.Invoke($null,@($x,$bars,$sp,$true))
    $review.Invoke($null,@($x,$bars,76))
}
Test-PanelCandidate
if ((Read-CandidateField 'Qualified') -or $x.Tag -ne '接近前高') {throw 'Near-high mistaken for a breakout'}
$near = (Read-CandidateField 'UncappedScore')
$evaluate.Invoke($null,@($x,$bars,$sp,$false))
if ((Read-CandidateField 'UncappedScore') -le $near) {throw 'Panel adjustment leaked into simulation'}
$x.Price = 10.55
Test-PanelCandidate
if (!(Read-CandidateField 'Qualified') -or (Read-CandidateField 'Trend').Length -ne 20) {throw 'Complete setup did not qualify'}
$x.InstFlow.MainNetWan = -20
Test-PanelCandidate
if ((Read-CandidateField 'Qualified')) {throw 'Net outflow allowed'}
$x.InstFlow.MainNetWan = 10
$x.InstFlow.HasFlowData = $false
Test-PanelCandidate
if ((Read-CandidateField 'Qualified')) {throw 'Missing flow allowed'}
$x.InstFlow.HasFlowData = $true
$bars.RemoveRange(0,2)
Test-PanelCandidate
if ((Read-CandidateField 'Qualified') -or $x.EntryZone -or $x.StopLoss) {throw 'Insufficient history'}
Write-Output 'Recommendation tests passed'
# Use fixed responses to exercise both ranking feeds without network access.
$hotType = [StockFloat.RecommendService].Assembly.GetType('StockFloat.HotLists')
$parseHot = $hotType.GetMethod('Parse',$flags)
$instance = [Reflection.BindingFlags]'Instance,NonPublic'
$east = '{"code":0,"data":[{"sc":"SZ002467","rk":1},{"sc":"SZ002467","rk":14},{"sc":"SH600000","rk":100},{"sc":"SZ000001","rk":101}]}'
$ths = '{"status_code":0,"data":{"stock_list":[{"market":33,"code":"002467","order":2},{"market":17,"code":"600001","order":5}]}}'
$combined = $parseHot.Invoke($null,@($east,$ths))
$entries = $hotType.GetField('Entries',$instance).GetValue($combined)
if ($entries.Count -ne 3 -or !$entries.ContainsKey('sh600001')) {throw 'Rank symbol mapping or deduplication failed'}
$pop = $entries['sz002467']
$bonus = $pop.GetType().GetProperty('Bonus',$instance)
if ($bonus.GetValue($pop) -ne 5 -or $bonus.GetValue($entries['sh600000']) -ne 0.1) {throw 'Rank bonus bounds failed'}
$single = $parseHot.Invoke($null,@('<html>501</html>',$ths))
if ($hotType.GetField('Entries',$instance).GetValue($single).Count -ne 2) {throw 'Single feed fallback failed'}
$none = $parseHot.Invoke($null,@('{"code":1}','invalid'))
if ($hotType.GetField('Entries',$instance).GetValue($none).Count -ne 0) {throw 'Offline rankings must be empty'}
$x.GetType().GetField('Heat',$instance).SetValue($x,$pop)
Test-PanelCandidate
if ((Read-CandidateField 'Qualified')) {throw 'Popularity bypassed missing data guard'}
Write-Output 'Hot list checks passed'
