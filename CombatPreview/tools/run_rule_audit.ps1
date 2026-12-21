param([Parameter(Mandatory)][string]$GameDir,[Parameter(Mandatory)][string]$PreviewDll,
      [Parameter(Mandatory)][string]$OutputDirectory,[string]$Python="python")
$ErrorActionPreference="Stop"
function Invoke-AuditPython([string[]]$Arguments) {
    & $Python @Arguments
    if ($LASTEXITCODE -ne 0) { throw "Audit step failed: $($Arguments[0])" }
}
$managed=Join-Path $GameDir "Wrath_Data/Managed"
$out=[IO.Directory]::CreateDirectory($OutputDirectory).FullName
$database=Join-Path $out "combat-blueprints.sqlite"
$handlers=Join-Path $out "blueprint-handlers.csv"
$references=Join-Path $out "preview-type-references.csv"
Invoke-AuditPython @((Join-Path $PSScriptRoot "index_blueprints.py"),(Join-Path $GameDir "blueprints.zip"),$database)
& (Join-Path $PSScriptRoot "list_rule_handlers.ps1") -Managed $managed -Output $handlers
Invoke-AuditPython @((Join-Path $PSScriptRoot "report_class_handlers.py"),$database,$handlers,$out)
$assembly=[dnlib.DotNet.ModuleDefMD]::Load((Resolve-Path -LiteralPath $PreviewDll).Path)
try {
    $assembly.GetTypeRefs() | Select-Object @{n="fullName";e={$_.FullName}} | Export-Csv $references -NoTypeInformation
    Invoke-AuditPython @((Join-Path $PSScriptRoot "report_handler_evidence.py"),$out,$references)
    $gameAssembly=Join-Path $managed "Assembly-CSharp.dll"
    [pscustomobject]@{gameSha256=(Get-FileHash $gameAssembly).Hash; previewSha256=(Get-FileHash $PreviewDll).Hash;
        blueprintSha256=(Get-FileHash (Join-Path $GameDir "blueprints.zip")).Hash; previewVersion=$assembly.Assembly.Version.ToString()} |
        ConvertTo-Json | Set-Content (Join-Path $out "audit-versions.json") -Encoding utf8
} finally { $assembly.Dispose() }

Invoke-AuditPython @((Join-Path $PSScriptRoot "check_attack_migration.py"))
Invoke-AuditPython @((Join-Path $PSScriptRoot "rule_coverage.py"),$out,"--game",$GameDir,"--out",(Join-Path $out "rule-coverage"))
