<#
  Gate C walkthrough: generate -> approve -> preview -> dry run (-> real push twice with -Push).
  Run from the CRMSync folder while the API is running:
      .\scripts\run-gate-c.ps1             # stops after the dry run, writes nothing to Salesforce
      .\scripts\run-gate-c.ps1 -Push       # also pushes for real, twice (the second run should skip everything)
      .\scripts\run-gate-c.ps1 -MappingId <id> -RejectRuleIds 4,8   # reuse a draft, reject rules 4 and 8, then continue
#>
param(
    [string]$Base = "http://localhost:5190",
    [string]$Instruction = "Status A means Customer, P means Prospect. Trim names. Ignore InternalNotes.",
    [switch]$Push,
    [string]$MappingId,
    [long[]]$RejectRuleIds = @()
)

$ErrorActionPreference = "Stop"

function Call([string]$Method, [string]$Path, $Body = $null, [int]$Timeout = 60) {
    $req = @{ Method = $Method; Uri = "$Base$Path"; TimeoutSec = $Timeout; Headers = @{ "X-User" = "ujjwal" } }
    if ($null -ne $Body) {
        $req.ContentType = "application/json"
        $req.Body = ($Body | ConvertTo-Json -Depth 6)
    }
    try {
        Invoke-RestMethod @req
    }
    catch {
        Write-Host "FAILED: $Method $Path" -ForegroundColor Red
        if ($_.ErrorDetails.Message) { Write-Host $_.ErrorDetails.Message } else { Write-Host $_.Exception.Message }
        throw
    }
}

function Wait-Run([string]$RunId) {
    for ($i = 0; $i -lt 150; $i++) {
        $run = Call "GET" "/sync/runs/$RunId"
        if ($run.run.status -ne "Running") { return $run }
        Start-Sleep -Seconds 2
    }
    throw "The run did not finish within 5 minutes."
}

function Show-Run($Details) {
    $r = $Details.run
    Write-Host ("  status={0} read={1} succeeded={2} failed={3} skipped={4}" -f $r.status, $r.rowsRead, $r.rowsSucceeded, $r.rowsFailed, $r.rowsSkipped)
    if ($r.dryRun) { Write-Host ("  wouldCreate={0} wouldUpdate={1}" -f $r.dryRun.wouldCreate, $r.dryRun.wouldUpdate) }
    foreach ($e in $Details.errors) { Write-Host ("  ERROR key={0} {1}: {2}" -f $e.sourceKey, $e.errorCode, $e.errorMessage) -ForegroundColor Yellow }
}

function Show-Mapping($M) {
    Write-Host ("  mappingId={0} version={1} status={2} errors={3} warnings={4}" -f $M.header.mappingId, $M.header.version, $M.header.status, $M.validation.errorCount, $M.validation.warningCount)
    foreach ($rule in $M.rules) {
        Write-Host ("  rule {0,-4} {1} -> {2} [{3}] confidence {4} ({5})" -f $rule.ruleId, $rule.rule.sourceColumn, $rule.rule.targetField, $rule.rule.transform.type, $rule.rule.confidence, $rule.reviewStatus)
    }
    foreach ($issue in $M.validation.issues) { Write-Host ("  {0} {1}: {2}" -f $issue.severity, $issue.code, $issue.message) -ForegroundColor Yellow }
}

if ($MappingId) {
    Write-Host "`n1. Using the existing mapping $MappingId" -ForegroundColor Cyan
    $id = $MappingId
    $m = Call "GET" "/mappings/$id"
    foreach ($ruleId in $RejectRuleIds) {
        Write-Host "  rejecting rule $ruleId"
        $m = Call "PATCH" "/mappings/$id/rules/$ruleId" @{ action = "Reject" }
    }
    Show-Mapping $m
}
else {
    Write-Host "`n1. Generating a mapping (the model can take several minutes on a CPU)..." -ForegroundColor Cyan
    $m = Call "POST" "/mappings/generate" @{ sourceTable = "dbo.Customer"; targetObject = "Account"; instruction = $Instruction } 900
    $id = $m.header.mappingId
    Show-Mapping $m
}

if ($m.validation.errorCount -gt 0) {
    Write-Host "`nThe draft has validation errors, so it cannot be approved." -ForegroundColor Red
    Write-Host "Reject the wrong rules by their number, for example:" -ForegroundColor Red
    Write-Host "  .\scripts\run-gate-c.ps1 -MappingId $id -RejectRuleIds 4,8" -ForegroundColor Red
    return
}

Write-Host "`n2. Approving..." -ForegroundColor Cyan
$a = Call "POST" "/mappings/$id/approve"
Write-Host ("  status={0} approvedBy={1}" -f $a.header.status, $a.header.approvedBy)

Write-Host "`n3. Preview (nothing is written)..." -ForegroundColor Cyan
$p = Call "POST" "/sync/push/preview" @{ mappingId = $id; limit = 10 }
foreach ($rec in $p.records) {
    Write-Host ("  " + ($rec.payload | ConvertTo-Json -Compress))
    foreach ($issue in $rec.issues) { Write-Host ("    {0} {1}: {2}" -f $issue.severity, $issue.code, $issue.message) -ForegroundColor Yellow }
}

Write-Host "`n4. Dry run..." -ForegroundColor Cyan
$d = Call "POST" "/sync/push" @{ mappingId = $id; mode = "DryRun" }
Show-Run (Wait-Run $d.runId)

if (-not $Push) {
    Write-Host "`nDry run done. Run again with -Push to write to Salesforce." -ForegroundColor Green
    return
}

Write-Host "`n5. Real push (Full)..." -ForegroundColor Cyan
$f1 = Call "POST" "/sync/push" @{ mappingId = $id; mode = "Full" }
Show-Run (Wait-Run $f1.runId)

Write-Host "`n6. Same push again: every row should be skipped..." -ForegroundColor Cyan
$f2 = Call "POST" "/sync/push" @{ mappingId = $id; mode = "Full" }
Show-Run (Wait-Run $f2.runId)

Write-Host "`nNow open Salesforce and check the Accounts: SourceId__c = 1 and 2, no duplicates." -ForegroundColor Green