$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot 'Test-AnalysisDelay366.ps1')
# Replace only the clock in the TEST copies of the two production functions.
# The installed files and the machine clock are unchanged.
foreach($name in @('New-PlaybackAudioToken','Renew-PlaybackAudioToken')){
 $body=(Get-Command $name).ScriptBlock.ToString().Replace('[datetime]::UtcNow','$script:virtualNow')
 . ([scriptblock]::Create("function $name {"+$body+'}'))
}
$script:virtualNow=[datetime]::SpecifyKind([datetime]'2026-11-24T00:00:00',[DateTimeKind]::Utc)
$origin=$script:virtualNow
$auth=New-Object DelayAuth
$session=@{Auth=$auth;Token='';TokenUser='';TokenExpires=$origin}
$analysisId=[guid]::NewGuid();$originalId=$analysisId
New-PlaybackAudioToken $session
$firstToken=$session.Token;$firstUser=$session.TokenUser;$firstExpiry=$session.TokenExpires
for($hour=1;$hour -le 240;$hour++){
 $script:virtualNow=$origin.AddHours($hour)
 Renew-PlaybackAudioToken $session
 if($session.Token -cne $firstToken -or $session.TokenUser -ne $firstUser -or $analysisId -ne $originalId){throw 'Multi-day renewal replaced analysis or credential identity.'}
 $remaining=($session.TokenExpires-$script:virtualNow).TotalDays
 if($remaining -le 2 -or $remaining -gt 3){throw 'Renewal did not maintain a finite three-day credential.'}
}
if($auth.Calls -ne 1 -or $auth.Renewals -ne 10 -or $script:virtualNow -le $firstExpiry){throw 'Test did not cross the original three-day boundary with ten renewals.'}
'PASS: 10 simulated days, 240 hourly advances, 10 renewals, same user/secret; finite three-day validity at every step. No actual 10-day soak was performed.'
