param([string]$SolutionRoot=(Split-Path (Split-Path $PSScriptRoot -Parent) -Parent))
$ErrorActionPreference='Stop'
$ma=Join-Path $SolutionRoot 'MachiningMonitor.Core/Compatibility/PowerShell366/MA'
. (Join-Path $ma 'Language.ps1')
. (Join-Path $ma 'Playback_Broadcast.ps1')
. (Join-Path $ma 'Recording_Selection.ps1')
$testRoot=Join-Path ([IO.Path]::GetTempPath()) ('playback-profile-ui-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testRoot)
function Get-PlaybackPortRoot{return (Join-Path $testRoot 'ports')}
function Save-RecordingListLayout{}
$form=$null;$timer=$null
try{
    Start-ApplicationBroadcast -ManagementOnly -ConfigurationPath (Join-Path $testRoot 'playback_broadcast.json')
    function Initialize-PlaybackBroadcast{
        $r=Get-ApplicationBroadcast
        $r.Engine=New-Module -ScriptBlock {function Get-LocalIPv4{};Export-ModuleMember -Function *}
    }
    # Open twice through the actual browser button. Neither click may close the list.
    $recording=Join-Path $testRoot 'recording';[void][IO.Directory]::CreateDirectory($recording)
    function Start-Process{param($FilePath,$ArgumentList,$WindowStyle,[switch]$PassThru)$script:launches+=,@{File=$FilePath;Arguments=$ArgumentList;Style=$WindowStyle}}
    $script:launches=@()
    $form=New-RecordingSelectionForm $testRoot
    $form.ShowInTaskbar=$false;$form.WindowState='Minimized';$form.Show();[Windows.Forms.Application]::DoEvents()
    $form.Tag.List.Items.Clear();$item=New-Object Windows.Forms.ListViewItem('test');$item.Tag=$recording;[void]$form.Tag.List.Items.Add($item)
    $item.Selected=$true;$item.Focused=$true;[Windows.Forms.Application]::DoEvents();$form.Tag.Open.Enabled=$true
    # The real settings button must open common options directly, with no profile or MachineId controls.
    $timer=New-Object Windows.Forms.Timer;$timer.Interval=100
    $timer.Add_Tick({
        foreach($d in @([Windows.Forms.Application]::OpenForms)){
            if($d.Name -eq 'PlaybackProfilePicker'){$script:uiFailure='Unexpected profile picker';$d.Close();$timer.Stop();return}
            if($d.Name -ne 'ApplicationBroadcastSettings'){continue}
            $timer.Stop();$script:sawCommon=$true
            if(@($d.Controls|Where-Object{$_.Text -match 'MachineId|Perfil'}).Count){$script:uiFailure='Manual machine/profile control remains.'}
            $d.DialogResult='Cancel';$d.Close()
        }
    });$timer.Start()
    $form.Tag.BroadcastSettings.PerformClick()
    if(-not $script:sawCommon -or $script:uiFailure){throw ('Common settings UI failed: '+$script:uiFailure)}
    $timer.Dispose();$timer=$null
    $form.Tag.Open.PerformClick();$form.Tag.Open.PerformClick()
    if($script:launches.Count -ne 2 -or -not $form.Visible -or $form.DialogResult -ne 'None'){throw 'Opening playback closed the recording browser or failed to launch independently.'}
    foreach($launch in $script:launches){
        $encoded=$launch.Arguments[-1];$command=[Text.Encoding]::Unicode.GetString([Convert]::FromBase64String($encoded))
        if($launch.Style -ne 'Hidden' -or $command -notmatch 'BroadcastConfigurationPath' -or $command -notmatch 'RecordingPath'){throw 'Independent launch omitted its common configuration/recording or exposed a console.'}
    }
    Write-Output 'PASS: settings open directly without profiles or manual MachineId; two recording opens launch automatically and keep the browser visible.'
}finally{
    if($timer){$timer.Stop();$timer.Dispose()};if($form){$form.Dispose()};Stop-ApplicationBroadcast
    if([IO.Path]::GetFullPath($testRoot).StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()))){Remove-Item -LiteralPath $testRoot -Recurse -Force}
}
