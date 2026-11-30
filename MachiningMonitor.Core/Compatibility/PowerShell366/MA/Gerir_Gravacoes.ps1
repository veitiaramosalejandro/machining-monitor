<#
Gerir_Gravacoes.ps1 - version 168.
Management entry point. Keep the recording browser open and launch isolated playback windows with automatic audio sessions. Child playback processes release their own resources.

Conventions: State/Context arguments and $script: variables hold shared UI/session data.
Functions that save preferences or metadata write JSON; media work is delegated to external tools.
Comments describe the current behavior.
#>
#Requires -Version 5.1
[CmdletBinding()]
param([string]$RecordingPath,[string]$BroadcastConfigurationPath)
# Dot-source shared helpers into this scope so their functions and script state are available to the caller.
. (Join-Path $PSScriptRoot 'Language.ps1')
# Dot-source shared helpers into this scope so their functions and script state are available to the caller.
. (Join-Path $PSScriptRoot 'Recordings_Location.ps1')
# Dot-source shared helpers into this scope so their functions and script state are available to the caller.
. (Join-Path $PSScriptRoot 'Recording_Selection.ps1')
# Dot-source shared helpers into this scope so their functions and script state are available to the caller.
. (Join-Path $PSScriptRoot 'Transition_Notice.ps1')
. (Join-Path $PSScriptRoot 'Playback_Broadcast.ps1')
$notice=$null
$recordingLease=$null
# Run the guarded application workflow. Catch reports failures; finally releases the resources allocated by this workflow.
try {
    if($RecordingPath){
        $recordingLease=Enter-RecordingPlayback $RecordingPath
        # Each child owns its audio port, loopback capture and analysis lifecycle.
        Start-ApplicationBroadcast -ConfigurationPath $BroadcastConfigurationPath
        if((Get-ApplicationBroadcast).Config.AnalyzerEnabled){
            # Fail clearly before playback when this recording has no permanent identity.
            [void](Get-PlaybackAnalysisMachine @{Split=@{Folder=$RecordingPath}})
        }
        & (Join-Path $PSScriptRoot 'Playback_Blocks.ps1') -RecordingPath $RecordingPath -ShowPlaybackErrors
        return
    }
    Start-ApplicationBroadcast -ManagementOnly
    $recordingsRoot=Get-RecordingsDirectory -Graphical
    if ([string]::IsNullOrWhiteSpace($recordingsRoot)) { return }
    $notice=New-Object MachiningMonitor.TransitionNotice
    # Opening playback is handled by the browser button without ending this modal loop.
    # Child windows continue independently when the browser is closed.
    [void](Select-RecordingGraphically $recordingsRoot $notice -CurrentRoot ([ref]$recordingsRoot))
} catch {
    if ($null -ne $notice) { $notice.Hide() }
    Add-Type -AssemblyName System.Windows.Forms
    [void][Windows.Forms.MessageBox]::Show($_.Exception.Message,'Machining Monitor',[Windows.Forms.MessageBoxButtons]::OK,[Windows.Forms.MessageBoxIcon]::Error)
    exit 1
}
finally { Stop-ApplicationBroadcast; if($recordingLease){$recordingLease.Dispose()}; if ($null -ne $notice) { $notice.Dispose() } }
