const fs=require('node:fs'),vm=require('node:vm'),assert=require('node:assert/strict'),path=require('node:path');
const source=fs.readFileSync(path.join(__dirname,'../../service/MachiningMonitor.Service/Recording/RecordingPage.cs'),'utf8');
const script=source.match(/<script>([\s\S]*?)<\/script>/)[1];new vm.Script(script);
const analysis=source.slice(source.indexOf('<h2>Análise por IA</h2>'),source.indexOf('<h2>Áudio</h2>'));
assert.ok(analysis.includes('analyzerRealtimeEnabled')&&analysis.includes('analyzerPlaybackEnabled'));
assert.ok(!analysis.includes('recordedAudioProfile'));
class Element{constructor(tag,text){this.tag=tag;this.textContent=text;this.children=[];this.value='';this.classList={toggle(){}};}append(...items){this.children.push(...items);}replaceChildren(){this.children=[];}setAttribute(){}}
const picker=new Element('select');const row=new Element('tr');let blocked=false;
const c=vm.createContext({console,el:(tag,text)=>new Element(tag,text),$:()=>picker,t:x=>x,refreshDevicePicker(){},readFields(){},deletionDialog:async(k,n,value)=>{blocked=value;return false;},sourcePasswordBindings:new WeakMap()});
vm.runInContext("let config={recordedAudioProfile:'Recorded',audioRtspProfiles:[{name:'Recorded'}],audioSourceType:'RTSP'},dirty=false,activeProfileIndex=-1;",c);
for(const name of ['refreshRecordedAudioProfiles','tableInput'])vm.runInContext(script.split(/\r?\n/).find(x=>x.startsWith('function '+name+'(')),c);
vm.runInContext(script.slice(script.indexOf('function deleteButton('),script.indexOf('function renderCameras(')),c);
vm.runInContext('refreshRecordedAudioProfiles()',c);assert.equal(picker.value,'Recorded');assert.equal(picker.children[1].value,'Recorded');
c.row=row;vm.runInContext("tableInput(row,config.audioRtspProfiles[0],'name')",c);
const input=row.children[0].children[0];input.value='Renamed';input.oninput();
assert.equal(vm.runInContext('config.recordedAudioProfile',c),'Renamed');assert.equal(picker.value,'Renamed');
(async()=>{
 const button=vm.runInContext("deleteButton('audio',0)",c);await button.onclick();assert.equal(blocked,true);
 vm.runInContext("config.recordedAudioProfile='';config.audioRtspProfiles=[{name:''}]",c);
 const emptyRow=new Element('tr');c.emptyRow=emptyRow;vm.runInContext("tableInput(emptyRow,config.audioRtspProfiles[0],'name')",c);
 const added=emptyRow.children[0].children[0];added.value='New source';added.oninput();assert.equal(vm.runInContext('config.recordedAudioProfile',c),'');
 const dictionary=script.slice(script.indexOf('const english ='),script.indexOf("let pageLanguage='pt'"));
 const translate=script.slice(script.indexOf('function t(text)'),script.indexOf('function updateLanguageButton('));const language=vm.createContext({});
 vm.runInContext(dictionary+"let pageLanguage='en';"+translate,language);
 for(const label of ['Análise por IA','Ativar análise em tempo real','Ativar análise ao reproduzir gravações','Áudio externo em tempo real','Áudio externo gravado']){language.label=label;assert.notEqual(vm.runInContext('t(label)',language),label);}
 console.log('PASS: AI controls, source placement, recorded profile rename/delete protection, empty selection and translations.');
})().catch(e=>{console.error(e);process.exitCode=1});
