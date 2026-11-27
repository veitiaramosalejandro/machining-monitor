const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),vm=require('node:vm');
const text=fs.readFileSync(path.join(__dirname,'../../service/MachiningMonitor.Service/Recording/RecordingPage.cs'),'utf8');
const fragment=text.match(/let configurationTransferBusy=false;([\s\S]*?)\nfunction confirmMissingSources/)[0].replace(/\nfunction confirmMissingSources$/,'');
const elements=new Map(),requests=[],notices=[],downloads=[];
function el(id){if(!elements.has(id))elements.set(id,{value:'',files:[],disabled:false,textContent:'',classList:{hidden:false,toggle(n,v){this.hidden=v},add(){},remove(){}},click(){},showModal(){this.open=true},close(){this.open=false;this.onclose?.()}});return elements.get(id)}
let discard=false,approve=false,confirm=false;
const context=vm.createContext({console,$:el,t:s=>s,hasUnsavedChanges:()=>true,confirmDiscardChanges:()=>discard,notice:(...v)=>notices.push(v),
 window:{confirm:()=>approve},URL:{createObjectURL:b=>{downloads.push(b);return 'blob:test'},revokeObjectURL(){}},Blob,setTimeout:f=>f(),
 document:{body:{append(){}},createElement:()=>({click(){},remove(){}})},connect:async()=>{},load:async()=>{},refresh:async()=>{},showSavedKey:key=>context.shownKey=key,
 api:async(route,method='GET',body)=>{requests.push({route,method,body});if(route.includes('configuration-export'))return {machineId:'id',configuration:{machineName:'Saved'}};if(route.endsWith('/preview'))return {machineId:'id',machineName:'<img src=x>',exists:true,revision:7,cameraCount:1,audioProfileCount:2,recordingsDirectory:'C:\\Recordings'};return {machineId:'id',machineName:'Machine',driverKey:'new-key'};}});
vm.runInContext("let canConfigure=true,config={machineName:'Unsaved'},saving=false,sourceCheckController=null,selectedMachine='id',dirty=true,credentialsDirty=false,keyMachine='';",context);
vm.runInContext(fragment,context);
const get=s=>vm.runInContext(s,context);
(async()=>{
 await el('#exportConfiguration').onclick();assert.equal(requests.length,0,'cancelled export sends no request');
 approve=true;await el('#exportConfiguration').onclick();assert.equal(requests[0].method,'GET');assert.equal(requests[0].body,undefined);assert.ok((await downloads[0].text()).includes('Saved'));assert.ok(!(await downloads[0].text()).includes('Unsaved'));assert.equal(get('dirty'),true);
 const count=requests.length;el('#importConfigurationFile').files=[{size:20,text:async()=>'{}'}];await el('#importConfigurationFile').onchange();assert.equal(requests.length,count,'discard refusal prevents import');
 discard=true;el('#importConfigurationFile').files=[{size:600000,text:async()=>'{}'}];await el('#importConfigurationFile').onchange();assert.equal(requests.length,count,'size limit checked before HTTP');
 el('#importConfigurationFile').files=[{size:2,text:async()=>'{bad'}];await el('#importConfigurationFile').onchange();assert.equal(requests.length,count,'malformed JSON sends no request');
 el('#importConfigurationFile').files=[{size:2,text:async()=>'{}'}];const pending=el('#importConfigurationFile').onchange();
 await new Promise(r=>setImmediate(r));assert.equal(el('#importConfigurationDialog').open,true);assert.ok(el('#importConfigurationSummary').textContent.includes('<img src=x>'));assert.ok(el('#importConfigurationSummary').textContent.includes('\nMachineId:'));
 el('#cancelImportConfiguration').onclick();await pending;assert.equal(get('dirty'),true,'cancel preserves original draft');assert.ok(!requests.some(x=>x.route.endsWith('configuration-import')));
 const importing=el('#importConfigurationFile').onchange();await new Promise(r=>setImmediate(r));await el('#confirmImportConfiguration').onclick();await importing;
 const commit=requests.find(x=>x.route.endsWith('configuration-import'));assert.equal(commit.body.confirmReplace,true);assert.equal(commit.body.expectedRevision,7);assert.equal(context.shownKey,'new-key');assert.equal(get('dirty'),false);assert.equal(el('#keyDialog').open,true);
 console.log('PASS: portable UI saved-only export, pending-edit confirmation, size/JSON rejection, read-only preview, cancellation, safe summary rendering, revision confirmation and new-key display.');
})().catch(e=>{console.error(e);process.exitCode=1});
