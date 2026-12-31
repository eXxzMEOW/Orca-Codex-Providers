param([Parameter(Mandatory)][string]$Before,[Parameter(Mandatory)][string]$After)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$baseline = @(Get-Content -LiteralPath $Before | ConvertFrom-Json)
$candidate = @(Get-Content -LiteralPath $After | ConvertFrom-Json)
if (!$baseline.Count -or $baseline.Count % 2 -or $baseline.Count -ne $candidate.Count) { throw 'Incomplete samples' }
$n = $baseline.Count / 2
function Summary($rows,$field) {
    $x = @($rows.$field | Sort-Object)
    $median = ($x[[math]::Floor(($n-1)/2)]+$x[[math]::Floor($n/2)])/2
    $p95 = $x[[math]::Ceiling(0.95*$n)-1]
    [string]::Format([cultureinfo]::InvariantCulture,'{0:F1}/{1:F1}',$median,$p95)
}
foreach ($mode in 'expanded','compact') {
    $a = @($baseline | Where-Object layout -eq $mode)
    $b = @($candidate | Where-Object layout -eq $mode)
    foreach ($rows in $a,$b) {
        if ($rows.Count -ne $n -or (Compare-Object (1..$n) $rows.iteration)) { throw "Missing or duplicate $mode run" }
    }
    foreach ($field in $a[0].psobject.Properties.Name) {
        if ($field -notin 'layout','iteration') {
            [pscustomobject]@{Mode=$mode; N=$n; Metric=$field; Before=Summary $a $field; After=Summary $b $field}
        }
    }
}
