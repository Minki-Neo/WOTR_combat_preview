param([Parameter(Mandatory)][string]$Managed,[Parameter(Mandatory)][string]$Output)
$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $Managed 'UnityModManager/dnlib.dll')
$game=[dnlib.DotNet.ModuleDefMD]::Load((Join-Path $Managed 'Assembly-CSharp.dll'))
$types=@{}
foreach($type in $game.GetTypes()) { $types[$type.FullName]=$type }

function Get-Handlers {
    foreach($type in $types.Values) {
        $attr=$type.CustomAttributes.Find('Kingmaker.Blueprints.JsonSystem.TypeIdAttribute')
        if(!$attr){continue}
        $current=$type
        $seen=@{}
        while($current) {
            foreach($method in $current.Methods) {
                if(!$method.HasBody){continue}
                $event=$null
                if($method.Name -match 'OnEvent(AboutToTrigger|DidTrigger)$' -and $method.MethodSig.Params.Count -eq 1){
                    $event=$method.MethodSig.Params[0].FullName
                } elseif($method.Name -eq 'RunAction' -and $method.MethodSig.Params.Count -eq 0){
                    $event='Action'
                }
                if ($method.Name -eq 'CreateRuntimeFactComponent' -and $method.MethodSig.Params.Count -eq 0 -and
                    $method.Body.Instructions.Where({$_.OpCode.Name -eq "newobj"}).Count -gt 0) {
                    $event="RuntimeComponentFactory"
                }
                if (!$event -and $method.Name -in @("OnTurnOn","OnTurnOff","OnActivate","OnDeactivate","OnFactActivate","OnFactDeactivate") -and $method.MethodSig.Params.Count -eq 0) {
                    $event="FactLifecycle"
                }
                if(!$event){continue}
                $key="$($method.Name)|$event"
                if($seen.ContainsKey($key)){continue}
                $seen[$key]=$true
                if (!($method.Body.Instructions | Where-Object { $_.OpCode.Name -notin @("ret","nop") } | Select-Object -First 1)) { continue }
                [pscustomobject]@{typeId=$attr.ConstructorArguments[0].Value.String;type=$type.FullName;event=$event;handler=$method.FullName}
                if ($event -eq 'RuntimeComponentFactory') {
                    # The Blueprint component can construct a nested runtime
                    # that subscribes to rule events itself. Index those handlers
                    # under the serialized component's identity as well.
                    $runtimeTypes = $method.Body.Instructions |
                        Where-Object {$_.OpCode.Name -eq "newobj" -and $_.Operand.DeclaringType.FullName.StartsWith($current.FullName + '/')} |
                        ForEach-Object {$_.Operand.DeclaringType.FullName} | Select-Object -Unique
                    foreach ($runtimeType in $runtimeTypes) {
                        $runtime = $types[$runtimeType]
                        foreach ($runtimeMethod in $runtime.Methods) {
                            if (!$runtimeMethod.HasBody -or $runtimeMethod.Name -notmatch 'OnEvent(AboutToTrigger|DidTrigger)$' -or
                                $runtimeMethod.MethodSig.Params.Count -ne 1) { continue }
                            if (!($runtimeMethod.Body.Instructions | Where-Object {$_.OpCode.Name -notin @("ret","nop")} | Select-Object -First 1)) { continue }
                            [pscustomobject]@{typeId=$attr.ConstructorArguments[0].Value.String;type=$type.FullName;
                                event=$runtimeMethod.MethodSig.Params[0].FullName;handler=$runtimeMethod.FullName}
                        }
                    }
                }
            }
            if(!$current.BaseType){break}
            $current=$types[($current.BaseType.FullName -replace '<.*','')]
        }
    }
}
Get-Handlers | Sort-Object type,event,handler | Export-Csv -LiteralPath $Output -NoTypeInformation -Encoding utf8

