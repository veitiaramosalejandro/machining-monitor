// Execute the actual page handlers with a small test DOM; no browser or external packages are required.
const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../../service/MachiningMonitor.Service/Recording/RecordingPage.cs'),'utf8');
const script=source.match(/<script>([\s\S]*?)<\/script>/)[1];
new vm.Script(script); // Check syntax for the complete page, not only extracted handlers.
const elements=new Map(),events={};
function element(selector){if(!elements.has(selector))elements.set(selector,{value:'',checked:false,disabled:false,textContent:'',dataset:{},selectedOptions:[{textContent:''}],classList:{add(){},remove(){}},removeAttribute(){},addEventListener(){},closest(){return this}});return elements.get(selector);}
const context=vm.createContext({console,window:{confirm:()=>false,addEventListener:(name,fn)=>events[name]=fn},$:element,
 t:x=>x,notice(){},hideCompatibility(){},clearInterval(){},accessMode:async()=>{},load:async()=>{context.loads++;},refresh:async()=>{},
 api:async()=>{context.requests++;return {};},loads:0,requests:0,readFields(){},saveFeedback(){},
 confirmMissingSources:async()=>true,confirmBlankPasswords:async()=>true,
 loadFields:()=>vm.runInContext('dirty=false',context)});
vm.runInContext("let dirty=false,credentialsDirty=false,saving=false,connected=true,config={},poll=null,apiKey='test',selectedMachine='original',machineNames={};",context);
const starts=["function hasUnsavedChanges", "function confirmDiscardChanges", "function updateFailurePolicyControls", "$('#logout').onclick", "$('#reload').onclick", "$('#machine').onchange", "$('#configuration').onsubmit", "window.addEventListener('beforeunload'"];
for(const prefix of starts){const line=script.split(/\r?\n/).find(x=>x.startsWith(prefix));assert.ok(line,prefix);vm.runInContext(line,context);}
const set=s=>vm.runInContext(s,context),get=s=>vm.runInContext(s,context);
(async()=>{
 element('[data-field="mode"]').value='VIDEO_AUDIO';element('[data-field="allowAudioOnlyFallback"]').checked=true;
 set('updateFailurePolicyControls()');assert.equal(element('[data-field="allowAudioOnlyFallback"]').disabled,false);
 element('[data-field="stopOnlyWhenAllDevicesUnavailable"]').checked=true;set('updateFailurePolicyControls()');assert.equal(element('[data-field="allowAudioOnlyFallback"]').disabled,true);
 element('[data-field="stopOnlyWhenAllDevicesUnavailable"]').checked=false;element('[data-field="mode"]').value='VIDEO';set('updateFailurePolicyControls()');assert.equal(element('[data-field="allowAudioOnlyFallback"]').disabled,true);
 element('[data-field="mode"]').value='VIDEO_AUDIO';set('updateFailurePolicyControls()');assert.equal(element('[data-field="allowAudioOnlyFallback"]').disabled,false);assert.equal(element('[data-field="allowAudioOnlyFallback"]').checked,true);
 set('dirty=true');await element('#logout').onclick();assert.equal(context.requests,0);assert.equal(get('connected'),true);
 await element('#reload').onclick();assert.equal(context.loads,0);
 element('#machine').value='other';await element('#machine').onchange();assert.equal(element('#machine').value,'original');
 let prevented=false;const ev={preventDefault(){prevented=true;}};events.beforeunload(ev);assert.equal(prevented,true);assert.equal(ev.returnValue,'');
 set('dirty=false;credentialsDirty=true');await element('#logout').onclick();assert.equal(context.requests,0);
 context.window.confirm=()=>true;await element('#logout').onclick();assert.equal(context.requests,1);assert.equal(get('hasUnsavedChanges()'),false);assert.equal(get('connected'),false);
 set('dirty=false;credentialsDirty=false');prevented=false;events.beforeunload({preventDefault(){prevented=true;}});assert.equal(prevented,false);
 set("connected=true;dirty=true;config={machineName:'Before',revision:1,cameras:[],audioRtspProfiles:[]};");
 context.api=async()=>{throw Error('save failed');};await element('#configuration').onsubmit({preventDefault(){}});assert.equal(get('dirty'),true);assert.equal(get('saving'),false);
 let resolve;context.api=()=>new Promise(r=>resolve=r);const saving=element('#configuration').onsubmit({preventDefault(){}});
 await new Promise(r=>setImmediate(r));set("config.machineName='Edited during save';dirty=true");resolve({machineName:'Before',revision:2});await saving;
 assert.equal(get('config.machineName'),'Edited during save');assert.equal(get('config.revision'),2);assert.equal(get('dirty'),true);
 assert.ok(script.includes('machineId:$(\'#newMachineGuid\').value.trim()'));
 assert.ok(script.includes('proposal.machineId'));
 console.log('PASS: page syntax, discard cancellation, logout, machine switch, reload, unload, credential edits, failed save, edits during save, proposed editable GUID.');
})().catch(error=>{console.error(error);process.exitCode=1;});
