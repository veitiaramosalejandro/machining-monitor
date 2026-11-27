const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
const page=fs.readFileSync(path.join(__dirname,'../../service/MachiningMonitor.Service/Recording/RecordingPage.cs'),'utf8');
const script=page.match(/<script>([\s\S]*?)<\/script>/)[1];new vm.Script(script);
assert.ok(!page.includes('id="checkSources"'));
const endpoint=fs.readFileSync(path.join(__dirname,'../../service/MachiningMonitor.Service/Recording/RecordingEndpoints.cs'),'utf8');
assert.ok(!endpoint.includes('&& !analysis.ApplyPlaybackSourceCredentials'));
assert.match(endpoint,/if \(source == "recorded-audio" && string\.IsNullOrEmpty\(snapshot\.AudioRtspPassword\)\)\s+analysis\.ApplyPlaybackSourceCredentials\(machine, snapshot\);/);
assert.ok(page.includes("addSourceCheck($('#audioDevicePicker'),'checkLiveAudio','live-audio')"));
assert.ok(page.includes("addSourceCheck($('#recordedAudioProfile'),'checkRecordedAudio','recorded-audio',true)"));
assert.ok(page.indexOf('id="checkCameras"')>page.indexOf('id="cameras"'));
assert.ok(page.includes('To perform the check, keep the Recording Manager open with audio broadcasting enabled.'));
const elements=new Map();
function $(id){if(!elements.has(id))elements.set(id,{value:id==='#machine'?'machine-1':'',disabled:false,style:{},replaceChildren(){},showModal(){},append(){}});return elements.get(id);}
const requests=[];
const context=vm.createContext({$,AbortController,t:x=>x,readFields(){},el:()=>({append(){}}),document:{createTextNode:x=>x},api:async(url,method,data)=>{requests.push({url,method,data});return {sources:[]};}});
vm.runInContext('let sourceCheckController=null,config={mode:"VIDEO_AUDIO",recordedAudioProfile:"Playback"},canConfigure=true;',context);
vm.runInContext(script.slice(script.indexOf('async function checkSources(source,button)'),script.indexOf('\nfunction saveFeedback')),context);
(async()=>{
 for(const [source,id] of [['live-audio','checkLiveAudio'],['recorded-audio','checkRecordedAudio'],['cameras','checkCameras']]){
  await vm.runInContext(`checkSources('${source}',$('#${id}'))`,context);
  assert.equal(requests.at(-1).url,'/api/recording/check-sources/machine-1?source='+source);
  assert.equal(requests.at(-1).method,'POST');assert.equal($('#'+id).disabled,false);
 }
 assert.equal(vm.runInContext('config.mode',context),'VIDEO_AUDIO');
 assert.equal(vm.runInContext('sourceCheckController',context),null);
 console.log('PASS: three independent page checks, button locations, playback hint, restored buttons and unchanged draft.');
})().catch(error=>{console.error(error);process.exitCode=1;});
