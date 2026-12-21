param([Parameter(Mandatory)][string]$Managed, [Parameter(Mandatory)][string]$PreviewZip,
      [Parameter(Mandatory)][string]$Output)
$ErrorActionPreference = 'Stop'
Add-Type -Path (Join-Path $Managed 'UnityModManager/dnlib.dll')
$game = [dnlib.DotNet.ModuleDefMD]::Load((Join-Path $Managed 'Assembly-CSharp.dll'))
$zip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path $PreviewZip))
try {
    $stream = $zip.GetEntry('CombatPreview/CombatPreview.dll').Open()
    $bytes = [IO.MemoryStream]::new()
    $stream.CopyTo($bytes)
    $preview = [dnlib.DotNet.ModuleDefMD]::Load($bytes.ToArray())
} finally { $zip.Dispose() }

function Find-Flags($module, [bool]$gameRules) {
    foreach ($type in $module.GetTypes()) {
        foreach ($method in $type.Methods) {
            if ($gameRules -and $type.FullName -notlike 'Kingmaker.RuleSystem.*' -and $method.Name -notlike 'OnEvent*Trigger') { continue }
            if (!$method.HasBody) { continue }
            $seen = @{}
            foreach ($ins in $method.Body.Instructions) {
                if ($ins.OpCode.Name -ne 'ldfld') { continue }
                $field = $ins.Operand
                if ($field.DeclaringType.FullName -ne 'Kingmaker.UnitLogic.UnitMechanicFeatures') { continue }
                $flag = $field.Name.String
                if (!$seen.ContainsKey($flag)) {
                    $seen[$flag] = $true
                    [pscustomobject]@{flag=$flag; method=$method.FullName}
                }
            }
        }
    }
}

$readers = @(Find-Flags $preview $false | Group-Object -AsHashTable -AsString -Property flag)
$lookup = $readers[0]
Find-Flags $game $true | ForEach-Object {
    $matchesForFlag = $lookup[$_.flag]
    [pscustomobject]@{gameMvid=$game.Mvid; previewVersion=$preview.Assembly.Version.ToString(); flag=$_.flag;
        gameConsumer=$_.method; directPreviewReaders=($matchesForFlag.method -join ' | ');
        status=if ($matchesForFlag) {'DirectReadOnly-SemanticsUnverified'} else {'NoDirectRead-ReviewRequired'}}
} | Export-Csv -LiteralPath $Output -NoTypeInformation -Encoding utf8
