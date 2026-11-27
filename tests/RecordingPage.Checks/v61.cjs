const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
const script=fs.readFileSync(path.join(__dirname,'../../service/MachiningMonitor.Service/Recording/RecordingPage.cs'),'utf8').split('<script>')[1].split('</script>')[0];
new vm.Script(script);
const prefixes=['function canonicalConfiguration(','function configurationSnapshot(','function hasMachineChanges(','function hasCredentialChanges(','function credentialsSnapshot(','function hasUnsavedChanges(','async function saveConfiguration(',"$('#machine').onchange="];
const code=prefixes.map(p=>{const line=script.split('\n').find(l=>l.startsWith(p));assert.ok(line,p);return line}).join('\n');
const A='11111111-2222-3333-4444-555555555555',B='aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee';
function setup(choice='cancel'){
const fields={},calls=[],store={[A]:{machineName:'CNC A',revision:1,cameras:[],audioRtspProfiles:[],preferences:{}},[B]:{machineName:'CNC B',revision:1,cameras:[],audioRtspProfiles:[],preferences:{}}};
const $=s=>fields[s]??={value:s==='#machine'||s==='#machineGuid'?A:'',checked:false,disabled:false,dataset:{},selectedOptions:[{textContent:''}],reportValidity:()=>true};
const name=$('[data-field="machineName"]');name.value='CNC A';name.type='text';name.dataset.field='machineName';
const c={$,$: $,document:{querySelectorAll:()=>[name]},structuredClone,config:structuredClone(store[A]),canConfigure:true,selectedMachine:A,machineNames:{[A]:'CNC A',[B]:'CNC B'},saving:false,sourceCheckController:null,configurationTransferBusy:false,switchingMachine:false,credentialsDirty:false,savedConfigurationSnapshot:null,savedCredentialsSnapshot:null,readCount:0,prompts:0,failed:false,changesDuringSave:false,choice,
readFields(){c.readCount++;c.config.machineName=name.value},loadFields(markSaved=true){name.value=c.config.machineName;if(markSaved)c.savedConfigurationSnapshot=c.configurationSnapshot()},saveFeedback(){},notice(){},
confirmMissingSources:async()=>c.sourcesConfirmed!==false,confirmBlankPasswords:async()=>true,chooseMachineChange:async()=>{c.prompts++;return c.choice},
api:async(url,method,body)=>{calls.push({url,method,body:structuredClone(body)});if(c.failed)throw Error('save failed');const id=url.split('/').pop();assert.equal(method,'PUT');assert.equal(id,A,'save must target current machine, never target picker machine');store[id]=structuredClone(body);store[id].revision++;if(c.changesDuringSave)name.value='Edit while saving';return structuredClone(store[id])},
load:async()=>{c.selectedMachine=$('#machine').value;c.config=structuredClone(store[c.selectedMachine]);$('#machineGuid').value=c.selectedMachine;c.loadFields()},refresh:async()=>{}};
vm.createContext(c);vm.runInContext(code,c);c.savedConfigurationSnapshot=c.configurationSnapshot();c.savedCredentialsSnapshot=c.credentialsSnapshot();return {c,$,store,calls,name,async change(){ $('#machine').value=B;await $('#machine').onchange()}};
}
(async()=>{
let t=setup();t.c.credentialsDirty=true;t.$('#adminUser').value='Pending account edit';assert.equal(t.c.hasMachineChanges(),false);assert.equal(t.c.hasUnsavedChanges(),true);await t.change();assert.equal(t.c.selectedMachine,B);assert.equal(t.c.prompts,0);assert.equal(t.calls.length,0);
t=setup();t.c.config={preferences:{},audioRtspProfiles:[],cameras:[],revision:99,machineName:'CNC A',hasAudioRtspPassword:true};assert.equal(t.c.hasMachineChanges(),false,'field ordering and server metadata are not user edits');assert.equal(t.c.readCount,0,'checking pending data does not mutate model');
t=setup('cancel');t.name.value='Edited';await t.change();assert.equal(t.c.selectedMachine,A);assert.equal(t.name.value,'Edited');assert.equal(t.calls.length,0);
t=setup('discard');t.name.value='Edited';await t.change();assert.equal(t.c.selectedMachine,B);assert.equal(t.store[A].machineName,'CNC A');assert.equal(t.calls.length,0);
t=setup('save');t.name.value='Edited';await t.change();assert.equal(t.c.selectedMachine,B);assert.equal(t.store[A].machineName,'Edited');assert.equal(t.calls.length,1);assert.equal(t.c.hasMachineChanges(),false);
t=setup('save');t.name.value='Edited';t.c.failed=true;await t.change();assert.equal(t.c.selectedMachine,A);assert.equal(t.$('#machine').value,A);assert.equal(t.c.hasMachineChanges(),true);assert.equal(t.c.saving,false);
t=setup('save');t.name.value='Edited';t.c.sourcesConfirmed=false;await t.change();assert.equal(t.c.selectedMachine,A);assert.equal(t.calls.length,0);
t=setup('save');t.name.value='Edited';t.c.changesDuringSave=true;await t.change();assert.equal(t.c.selectedMachine,A);assert.equal(t.c.hasMachineChanges(),true);
t=setup();t.name.value='Edited';assert.equal(await t.c.saveConfiguration(),true);assert.equal(t.c.hasMachineChanges(),false);await t.change();assert.equal(t.c.prompts,0,'save then switch has no false warning');assert.equal(t.c.selectedMachine,B);
console.log('PASS: save then switch; save/discard/cancel; save current machine; failed/cancelled save; concurrent edits; independent account settings; pure canonical comparison');
})().catch(e=>{console.error(e);process.exitCode=1});
