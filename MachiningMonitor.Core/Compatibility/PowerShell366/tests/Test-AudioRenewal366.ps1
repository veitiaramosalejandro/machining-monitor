$ErrorActionPreference='Stop'
Add-Type -Path (Join-Path $PSScriptRoot '../MA/Playback_AudioAccess.cs') -ReferencedAssemblies System.Web.Extensions
$auth=New-Object MachiningMonitor.Broadcast.AudioTokenAccess('127.0.0.1')
try{
 $token='a'*43;$user='test_renewal'
 $auth.SetToken($user,$token,[datetime]::UtcNow.AddHours(1))
 $authorize=$auth.GetType().GetMethod('Authorize',[Reflection.BindingFlags]'Instance,NonPublic')
 $req=New-Object 'Collections.Generic.Dictionary[string,object]'
 $req['action']='read';$req['path']='audio';$req['user']=$user;$req['password']=$token
 $args1=@($req.PSObject.BaseObject,'');if(-not $authorize.Invoke($auth,$args1)){throw 'Initial credential rejected.'}
 $old=($args1[1]|ConvertFrom-Json).expireAt
 $expiry=[datetime]::UtcNow.AddDays(3);$auth.RenewToken($user,$token,$expiry)
 $args2=@($req.PSObject.BaseObject,'');if(-not $authorize.Invoke($auth,$args2)){throw 'Renewal revoked the same credential.'}
 $new=($args2[1]|ConvertFrom-Json).expireAt
 if([datetime]$new -le [datetime]$old -or [Math]::Abs((([datetime]$new).ToUniversalTime()-$expiry).TotalSeconds) -gt 1){throw 'Renewal did not extend the RTSP validity to three days.'}
 try{$auth.RenewToken($user,('b'*43),$expiry);throw 'Wrong secret accepted.'}catch [Management.Automation.MethodInvocationException]{}
 $auth.RevokeToken();$args3=@($req.PSObject.BaseObject,'');if($authorize.Invoke($auth,$args3)){throw 'Explicit revocation no longer works.'}
 'PASS: RTSP renewal keeps identity and updates expiry; wrong secret rejected; explicit revocation preserved.'
}finally{$auth.Dispose()}
