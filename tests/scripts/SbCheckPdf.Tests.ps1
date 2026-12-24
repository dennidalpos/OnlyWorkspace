# Test di scripts\assets\update-sbcheck-pdf.ps1 con rilevamenti sintetici di sb check (sb non serve).
# Uso: pwsh -NoProfile -File tests\scripts\SbCheckPdf.Tests.ps1
$ErrorActionPreference = 'Stop'
$script = (Resolve-Path (Join-Path $PSScriptRoot '..\..\scripts\assets\update-sbcheck-pdf.ps1')).Path
$root = Join-Path ([IO.Path]::GetTempPath()) ("ow-sbcheckpdf-" + [Guid]::NewGuid().ToString('N').Substring(0, 8))
New-Item -ItemType Directory $root | Out-Null
$failures = 0
function Check($name, $ok) { if ($ok) { Write-Host "ok   $name" } else { Write-Host "FAIL $name" -ForegroundColor Red; $script:failures++ } }
function Finding($fp, $path, $excerpt, $rule = 'email') { [ordered]@{ rule = $rule; kind = 'personal'; path = $path; line = 19; surface = 'abc'; excerpt = $excerpt; fingerprint = $fp } }
function Run($findings) {
  $json = Join-Path $root ([Guid]::NewGuid().ToString('N') + '.json')
  ConvertTo-Json -InputObject @($findings) -Depth 4 | Set-Content $json -Encoding utf8
  $out = & pwsh -NoProfile -File $script -Repo $root -FindingsJson $json
  [pscustomobject]@{ Code = $LASTEXITCODE; Out = ($out -join "`n"); Ignore = [IO.File]::ReadAllText((Join-Path $root '.sbcheck-ignore')) }
}
try {
  # Il file esistente non finisce con a capo: la prima riga nuova non deve incollarsi all'ultima.
  [IO.File]::WriteAllText((Join-Path $root '.sbcheck-ignore'), "# Reviewed false positives`naaaa000000000001 Binary PDF stream noise, no real address")
  $r = Run @(
    (Finding 'aaaa000000000001' 'assets/deck/x.pdf' 'i@j.Ci'),  # sb-check: ignore (synthetic PDF noise)
    (Finding 'bbbb000000000002' 'assets/deck/x.pdf' 'qLnVE%Z@D.dlFFV'),  # sb-check: ignore (synthetic PDF noise)
    (Finding 'bbbb000000000002' 'assets/deck/x.pdf' 'qLnVE%Z@D.dlFFV'),  # sb-check: ignore (synthetic PDF noise)
    (Finding 'cccc000000000003' 'assets/print/y.pdf' 'Bl@iH.EqKiU'))  # sb-check: ignore (synthetic PDF noise)
  $lines = $r.Ignore -split "`n" | Where-Object { $_ }
  Check 'solo rumore PDF: esce con 0' ($r.Code -eq 0)
  Check 'aggiunge le impronte nuove una volta sola' (($lines | Where-Object { $_ -like 'bbbb000000000002 *' }).Count -eq 1 -and ($lines -contains 'cccc000000000003 Binary PDF stream noise, no real address'))
  Check 'non ripete le impronte già note' (($lines | Where-Object { $_ -like 'aaaa000000000001 *' }).Count -eq 1)
  Check 'mantiene intestazione e righe esistenti' ($lines[0] -eq '# Reviewed false positives' -and $lines.Count -eq 4)

  $r = Run @(
    (Finding 'dddd000000000004' 'assets/deck/x.pdf' 'team@studio.example'),
    (Finding 'eeee000000000005' 'docs/guide.md' 'X@Y.Zq'),  # sb-check: ignore (synthetic PDF noise)
    (Finding 'ffff000000000006' 'assets/deck/x.pdf' 'ghp_x' 'token'),
    (Finding 'abab000000000007' 'assets/deck/x.pdf' 'Qz@k.Pw'))  # sb-check: ignore (synthetic PDF noise)
  Check 'altro da rivedere: esce con 1' ($r.Code -eq 1)
  Check 'indirizzo plausibile nel PDF non ignorato' ($r.Ignore -notmatch 'dddd000000000004' -and $r.Out -match 'team@studio\.example')
  Check 'file non PDF non ignorato' ($r.Ignore -notmatch 'eeee000000000005' -and $r.Out -match 'docs/guide\.md')
  Check 'altra regola non ignorata' ($r.Ignore -notmatch 'ffff000000000006' -and $r.Out -match 'token')
  Check 'il rumore accanto agli altri viene comunque aggiunto' ($r.Ignore -match 'abab000000000007 Binary PDF')

  $before = $r.Ignore
  $r = Run @()
  Check 'nessun rilevamento: esce con 0 e non tocca il file' ($r.Code -eq 0 -and $r.Ignore -eq $before)
} finally {
  Remove-Item $root -Recurse -Force -ErrorAction SilentlyContinue
}
if ($failures) { Write-Host "$failures test falliti" -ForegroundColor Red; exit 1 }
Write-Host 'SbCheckPdf: tutti i test superati'
