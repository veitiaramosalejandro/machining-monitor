const fs=require('node:fs'),assert=require('node:assert/strict'),path=require('node:path'),os=require('node:os');
const {chromium}=require(path.join(path.dirname(path.dirname(process.execPath)),'node_modules/playwright'));
(async()=>{
 const source=fs.readFileSync(path.join(__dirname,'../../service/MachiningMonitor.Service/Recording/RecordingPage.cs'),'utf8');
 const html=source.split('""""')[1];
 const browser=await chromium.launch({headless:true,executablePath:'C:/Program Files (x86)/Microsoft/Edge/Application/msedge.exe'});
 const page=await browser.newPage({viewport:{width:1280,height:1000}});
 await page.route('**/*',async route=>{if(route.request().url()==='http://preview.local/')return route.fulfill({contentType:'text/html',body:html});return route.fulfill({contentType:'application/json',body:'{}'});});
 await page.goto('http://preview.local/');
 await page.waitForLoadState('networkidle');
 await page.evaluate(()=>{
  config={machineName:'Máquina de teste',enabled:false,analyzerRealtimeEnabled:true,analyzerPlaybackEnabled:true,analyzerHost:'localhost',analyzerPort:7444,analyzerCertificateSha256:'',recordedAudioProfile:'Gravações',audioSourceType:'RTSP',audioRtspUrl:'rtsp://192.168.1.20/audio',audioRtspUsername:'',audioRtspPassword:null,audioRtspGainDb:0,audioVolumePercent:100,audioRtspProfiles:[{name:'Tempo real',audioRtspUrl:'rtsp://192.168.1.20/audio',audioRtspUsername:'',audioRtspPassword:null,gainDb:0},{name:'Gravações',audioRtspUrl:'rtsp://127.0.0.1:8555/audio',audioRtspUsername:'',audioRtspPassword:null,gainDb:0}],cameras:[],preferences:{},mode:'AUDIO',stopOnlyWhenAllDevicesUnavailable:true};
  canConfigure=true;selectedMachine='preview';loadFields(false);
  document.querySelector('#login').classList.add('hidden');document.querySelector('#webAccess').classList.remove('hidden');document.querySelector('#workspace').classList.remove('hidden');document.querySelector('#configuration').classList.remove('hidden');
  document.querySelector('#machineIdentity').classList.remove('hidden');selectSettingsTab('audio');
  document.querySelector('header').style.display='none';if(document.querySelector('.intro'))document.querySelector('.intro').style.display='none';
 });
 
 const labels=['Máquina','Dispositivo de controlo','Análise por IA','Áudio','Câmaras','Gravação','Gravações recentes','Acesso'];
 assert.deepEqual(await page.locator('[role=tab]').allTextContents(),labels);
 for(const name of ['machine','control','analysis','audio','cameras','recording','recent','access']){
  await page.locator('#tab-'+name).click();
  assert.equal(await page.locator('[role=tab][aria-selected=true]').count(),1);
  assert.equal(await page.locator('[data-settings-panel]:visible').count(),name==='recording'?2:1);
 }
 await page.locator('#tab-control').click();
 assert.equal(await page.locator('#controlDeviceKey').isVisible(),true);
 assert.equal(await page.locator('#controlDeviceKey').textContent(),'Chave do dispositivo');
 assert.equal(await page.locator('#controlDeviceKey').evaluate(e=>e.closest('[data-settings-panel]').dataset.settingsPanel),'control');
 assert.equal(await page.getByRole('button',{name:'Verificar ligação ao dispositivo',exact:true}).isVisible(),true);
 for(const field of ['controlDeviceRealtimeEnabled','controlDevicePlaybackEnabled']){
  await page.locator('[data-field='+field+']').check();
  assert.equal(await page.locator('[data-field='+field+']').isChecked(),true);
 }
 await page.screenshot({path:path.join(os.tmpdir(),'machiningmonitor-v153-control.png'),fullPage:true});
 await page.locator('#tab-machine').click();assert.equal(await page.locator('#controlDeviceKey').isVisible(),false);
 await page.locator('#tab-control').click();
 assert.equal(await page.locator('[data-field=controlDeviceRealtimeEnabled]').isChecked(),true);
 await page.locator('#tab-audio').click();assert.equal(await page.locator('#recordedAudioProfile').isVisible(),true);
 await page.locator('#recordedAudioProfile').selectOption('Tempo real');
 await page.locator('#tab-analysis').click();assert.equal(await page.locator('#recordedAudioProfile').isVisible(),false);
 await page.locator('#tab-control').click();
 assert.equal(await page.locator('#controlDeviceKey').isVisible(),true);
 assert.equal(await page.locator('#controlDeviceKey').textContent(),'Chave do dispositivo');
 assert.equal(await page.locator('#controlDeviceKey').evaluate(e=>e.closest('[data-settings-panel]').dataset.settingsPanel),'control');
 assert.equal(await page.getByRole('button',{name:'Verificar ligação ao dispositivo',exact:true}).isVisible(),true);
 for(const field of ['controlDeviceRealtimeEnabled','controlDevicePlaybackEnabled']){
  await page.locator('[data-field='+field+']').check();
  assert.equal(await page.locator('[data-field='+field+']').isChecked(),true);
 }
 await page.screenshot({path:path.join(os.tmpdir(),'machiningmonitor-v153-control.png'),fullPage:true});
 await page.locator('#tab-machine').click();assert.equal(await page.locator('#controlDeviceKey').isVisible(),false);
 await page.locator('#tab-control').click();
 assert.equal(await page.locator('[data-field=controlDeviceRealtimeEnabled]').isChecked(),true);
 await page.locator('#tab-audio').click();assert.equal(await page.locator('#recordedAudioProfile').inputValue(),'Tempo real');
 assert.equal(await page.locator('[data-field=machineName]').evaluate(e=>e.form.id),'configuration');
 await page.locator('#tab-machine').click();await page.locator('[data-field=machineName]').fill('');
 await page.locator('#tab-audio').click();await page.evaluate(()=>document.querySelector('#configuration').reportValidity());
 assert.equal(await page.locator('#tab-machine').getAttribute('aria-selected'),'true');
 await page.locator('[data-field=machineName]').fill('Máquina de teste');await page.locator('#tab-audio').click();
 
 assert.equal(await page.locator('[data-field=audioSourceType]').count(),0);
 assert.equal(await page.locator('[data-field=audioVolumePercent]').count(),0);
 assert.equal(await page.locator('#detectAudio').count(),0);
 assert.equal(await page.locator('#machineKey').evaluate(e=>e.closest('[data-settings-panel]').dataset.settingsPanel),'machine');
 assert.equal(await page.locator('#reload').textContent(),'Recarregar configuração');
 await page.locator('#tab-analysis').click();
 await page.locator('[data-field=analyzerHost]').fill('draft.local');
 await page.route('**/api/recording/analyzer-check/**',async route=>{const data=route.request().postDataJSON();assert.equal(data.host,'draft.local');await route.fulfill({contentType:'application/json',body:JSON.stringify({message:'Ligação ao módulo de análise verificada (TLS e resposta do protocolo).'})})});
 await page.locator('#checkAnalyzer').click();await page.locator('#connectionCheckResult').filter({hasText:'verificada'}).waitFor();await page.locator('#closeConnectionCheck').click();
 await page.locator('#tab-audio').click();
 await page.screenshot({path:path.join(os.tmpdir(),'machiningmonitor-v100-audio.png'),fullPage:true});
 await page.setViewportSize({width:390,height:844});
 await page.locator('#tab-access').scrollIntoViewIfNeeded();assert.ok(await page.locator('#tab-access').isVisible());await page.locator('#tab-audio').scrollIntoViewIfNeeded();
 await page.screenshot({path:path.join(os.tmpdir(),'machiningmonitor-v100-mobile.png'),fullPage:true});
 await page.evaluate(()=>{canConfigure=false;selectSettingsTab('analysis')});
 assert.equal(await page.locator('[role=tab]:visible').count(),1);
 assert.equal(await page.locator('#tab-recent').getAttribute('aria-selected'),'true');

 await browser.close();console.log('PASS: eight tabs, panel placement, edits preserved, form validation, mobile layout and read-only access');
})().catch(e=>{console.error(e.message);process.exit(1)});
