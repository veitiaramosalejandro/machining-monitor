# Adds English comment-based help to the shared compatibility copy; original v366 files are untouched.
#Requires -Version 7.0
param([switch]$CheckOnly)
$ErrorActionPreference='Stop'
$folder=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../MachiningMonitor.Core/Compatibility/PowerShell366/MA'))
$verbs=@{Get='Returns';Read='Reads';Save='Persists';Write='Writes';New='Creates';Show='Displays';Invoke='Runs';Start='Starts';Stop='Stops';Close='Closes';Update='Updates';Test='Validates';Convert='Converts';ConvertTo='Converts';ConvertFrom='Converts';Set='Sets';Add='Adds';Remove='Removes';Publish='Publishes';Format='Formats';Initialize='Initializes';Find='Finds';Select='Selects';Copy='Copies';Complete='Completes';Sync='Synchronizes';Restore='Restores';Register='Registers';Wait='Waits for';Request='Requests';Resolve='Resolves';Clear='Clears';Enable='Enables';Disable='Disables';Prepare='Prepares';Refresh='Refreshes';Reset='Resets';Open='Opens';Measure='Measures';Search='Searches';Queue='Queues';Fit='Fits';Confirm='Confirms';Apply='Applies';Switch='Switches';Join='Joins';Move='Moves';Renew='Renews';Send='Sends';Export='Exports';Import='Imports';Process='Processes';Assert='Checks';Split='Splits';Protect='Protects';Unprotect='Unprotects';Release='Releases';Suspend='Suspends';Resume='Resumes'}
$count=0
foreach($file in Get-ChildItem -LiteralPath $folder -Filter '*.ps1'){
    $text=[IO.File]::ReadAllText($file.FullName)
    $tokens=$null;$errors=$null
    $ast=[Management.Automation.Language.Parser]::ParseInput($text,[ref]$tokens,[ref]$errors)
    if($errors.Count){throw ('Invalid source: '+$file.Name)}
    $functions=@($ast.FindAll({param($node)$node -is [Management.Automation.Language.FunctionDefinitionAst]},$true))
    foreach($function in $functions | Sort-Object {$_.Extent.StartOffset} -Descending){
        $count++
        if($function.GetHelpContent().Synopsis){continue}
        if($CheckOnly){throw ('Missing synopsis: '+$file.Name+' / '+$function.Name)}
        $parts=$function.Name.Split('-',2);$verb=$verbs[$parts[0]];if(-not $verb){$verb='Handles'}
        $subject=if($parts.Count -gt 1){$parts[1]}else{$parts[0]}
        $subject=[regex]::Replace($subject,'(?<=[a-z0-9])([A-Z])',' $1').ToLowerInvariant()
        $summary=$verb+' '+$subject+' for the v366 recording compatibility workflow.'
        $position=$function.Extent.StartOffset
        $lineStart=$text.LastIndexOf("`n",[Math]::Max(0,$position-1))+1
        $indent=[regex]::Match($text.Substring($lineStart),'^\s*').Value -replace '[\r\n]',''
        $help="`r`n"+$indent+"<#`r`n"+$indent+".SYNOPSIS`r`n"+$indent+$summary+"`r`n"+$indent+"#>`r`n"+$indent
        $text=$text.Insert($position,$help)
    }
    if(-not $CheckOnly){[IO.File]::WriteAllText($file.FullName,$text,(New-Object Text.UTF8Encoding($true)))}
}
Write-Output ('Checked '+$count+' PowerShell function summaries.')
