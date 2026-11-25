import { Player, time, parseTime, finite } from './player.js';
import { AudioPlots } from './audio.js';
import { WorkspaceLayout } from './layout.js';
const $ = id => document.getElementById(id);
const layout=new WorkspaceLayout();
const state = { library: 'recordings', entries: [], detail: null, id: null, tracks: [], parts: [], options: {}, zoom: 1, rangeStart: 0, analysis: null };
state.selected=new Set();
let qualities = [];
const colors = ['#aabac2', '#b62938', '#df6b3a', '#ce9709', '#23a487', '#08776b'];
const labels = { Machine:'Máquina', Operator:'Operador', Work:'Obra', Part:'Peça', PartMaterial:'Material da peça', Operation:'Operação', Strategy:'Estratégia', Tool:'Ferramenta', Type:'Tipo', Material:'Material', HeightMm:'Altura (mm)', DiameterMm:'Diâmetro (mm)', CornerRadiusMm:'Raio de canto (mm)', Flutes:'Dentes', RemainingUsePercent:'Utilização restante (%)', UsageTimeAtProgramStartMinutes:'Utilização ao iniciar (min)', Parameters:'Parâmetros', StkXY:'Sobremetal XY (mm)', StkZ:'Sobremetal Z (mm)', IncXY:'Incremento XY (mm)', IncZ:'Incremento Z (mm)', SpindleSpeed:'Rotação', FeedRate:'Avanço', ProgrammedRpm:'Rotação programada (RPM)', AdjustmentPercent:'Ajuste (%)', AdjustedRpm:'Rotação ajustada (RPM)', ProgrammedMmPerMin:'Avanço programado (mm/min)', AdjustedMmPerMin:'Avanço ajustado (mm/min)', Notes:'Notas', ProgramName:'Programa', ProgramPath:'Caminho do programa', MachineState:'Estado', MachineActivity:'Atividade', QualityClassification:'Qualidade' };
Object.assign(labels,{MachineName:'Máquina',ToolType:'Tipo de ferramenta',ToolTypeDesignation:'Designação do tipo de ferramenta',ToolMaterial:'Material da ferramenta',ToolMaterialDesignation:'Designação do material da ferramenta',ToolHeightMm:'Altura (mm)',ToolDiameterMm:'Diâmetro (mm)',ToolCornerRadiusMm:'Raio de canto (mm)',ToolTeethCount:'Dentes',ToolRemainingUsePercent:'Utilização restante (%)',ToolUsageTimeAtProgramStartMinutes:'Utilização ao iniciar (min)',ToolUsageTimeMinutes:'Utilização acumulada (min)',ProgrammedFeedMmPerMin:'Avanço programado (mm/min)',FeedOverridePercent:'Ajuste de avanço (%)',AdjustedFeedMmPerMin:'Avanço ajustado (mm/min)',ProgrammedSpindleRpm:'Rotação programada (RPM)',SpindleOverridePercent:'Ajuste de rotação (%)',AdjustedSpindleRpm:'Rotação ajustada (RPM)',ActualSpindleRpm:'Rotação lida (RPM)',ActualFeedMmPerMin:'Avanço lido (mm/min)',SPowerPercent:'Potência S (%)',WPowerPercent:'Potência W (%)',PartMaterialDesignation:'Designação do material da peça'});

/** Creates an interface element using text-safe content assignment. */
function el(tag, text, className) { const e = document.createElement(tag); if (text !== undefined) e.textContent = text; if (className) e.className = className; return e; }

/** Creates an action button with consistent asynchronous error handling. */
function button(text, action, className = 'mini') { const b = el('button', text, className); b.type = 'button'; b.addEventListener('click', event => { event.stopPropagation(); safe(action)(); }); return b; }

/** Displays an accessible operation status or error message. */
function notice(message, error = false) { $('notice').textContent = message; $('notice').className = error ? 'error' : ''; $('notice').hidden = false; clearTimeout(notice.timer); notice.timer = setTimeout(() => $('notice').hidden = true, error ? 12000 : 5000); }
const safe = action => async (...args) => { try { await action(...args); } catch (error) { notice(error.message, true); } };

/** Registers a control event with centralized operation error handling. */
function on(id, event, action) { $(id).addEventListener(event, safe(action)); }

/** Calls the authenticated manager API and handles expired browser sessions. */
async function api(path, method = 'GET', body) {
  const response = await fetch('/api' + path, { method, headers: { 'Content-Type': 'application/json', 'X-RecordingManager': '1' }, body: body === undefined ? undefined : JSON.stringify(body) });
  if (response.status === 401) { player.close(); $('workspace').hidden = true; $('login').hidden = false; $('logout').hidden = true; throw Error('Introduza a chave para entrar no gestor.'); }
  if (!response.ok) { const detail = await response.json().catch(() => ({})); throw Error(detail.title || (response.status === 429 ? 'Demasiadas tentativas. Aguarde um minuto.' : `Operação recusada (${response.status}).`)); }
  return response.status === 204 || response.headers.get('content-length') === '0' ? null : response.json().catch(() => null);
}
const endpoint = suffix => `/libraries/${state.library}/${state.id}${suffix || ''}`;
const player = new Player(position => tick(position), playing => { $('play').textContent = playing ? 'Ⅱ Pausar' : '▶ Reproduzir';$('playTop').textContent=$('play').textContent; });
player.onError = message => { $('mediaStatus').textContent = message; notice(message, true); };
const plots = new AudioPlots({ wave: $('wave'), spectrum: $('spectrum'), spectrogram: $('spectrogram') }, value => {
  $('rms').textContent = `RMS ${value.rms.toFixed(4)}`; $('peak').textContent = `${value.frequency.toFixed(1)} Hz`; $('rpm').textContent = `${Math.round(value.rpm).toLocaleString('pt-PT')} RPM estimadas`;
});
plots.isPlaying=()=>player.playing;

/** Loads shared contract options and opens the authenticated recording workspace. */
async function connect() { await api('/session'); $('login').hidden = true; $('workspace').hidden = false; $('logout').hidden = false; state.options = await api('/options'); qualities=state.options.qualities.map(option=>option.label); await loadCatalog(); await refreshJobs(); }
on('loginForm', 'submit', async event => { event.preventDefault(); await api('/login', 'POST', { key: $('key').value }); $('key').value = ''; await connect(); });
on('logout', 'click', async () => { await stopAnalysis(); await api('/logout', 'POST'); player.close(); plots.disconnect(); $('workspace').hidden = true; $('login').hidden = false; $('logout').hidden = true; });

/** Loads the currently selected recording library. */
async function loadCatalog() { state.library = $('library').value;state.selected.clear();$('selectAll').checked=false;$('deleteSelected').disabled=true;state.entries = await api(`/libraries/${state.library}`); renderCatalog(); }

/** Filters and sorts recording rows and creates their available actions. */
function renderCatalog() {
  let entries = state.entries.filter(e => `${e.name} ${e.start || ''} ${e.mode} ${e.machine} ${e.program} ${e.operation} ${e.toolType} ${e.notes}`.toLowerCase().includes($('search').value.toLowerCase()));
  entries = [...entries].sort((a,b) => $('sort').value === 'name' ? a.name.localeCompare(b.name) : $('sort').value === 'duration' ? b.duration - a.duration : (b.start || '').localeCompare(a.start || ''));
  $('recordings').replaceChildren(); $('count').textContent = `${entries.length} gravaç${entries.length === 1 ? 'ão' : 'ões'}`; $('empty').hidden = !!entries.length;
  for (const entry of entries) {
    const row = el('tr'); row.tabIndex = 0; row.addEventListener('dblclick', safe(() => open(entry.id))); row.addEventListener('keydown', safe(event => { if (event.key === 'Enter') return open(entry.id); }));
    const selected=el('input');selected.type='checkbox';selected.className='row-selection';selected.dataset.id=entry.id;selected.checked=state.selected.has(entry.id);selected.disabled=entry.active;selected.setAttribute('aria-label','Selecionar '+entry.name);selected.addEventListener('click',event=>event.stopPropagation());selected.addEventListener('change',()=>{selected.checked?state.selected.add(entry.id):state.selected.delete(entry.id);$('deleteSelected').disabled=state.selected.size===0;});
    const selectionCell=el('td');selectionCell.append(selected);row.append(selectionCell);
    row.append(el('td', entry.name), el('td', entry.start ? new Date(entry.start).toLocaleString('pt-PT') : '—'), el('td', time(entry.duration)),el('td',entry.machine||'—'),el('td',entry.program||'—'),el('td',entry.operation||'—'),el('td',entry.toolType||'—'),el('td', entry.mode || '—'),el('td',entry.notes||''));
    const status = el('td'); status.append(el('span', entry.active ? 'Em curso' : 'Disponível', 'badge' + (entry.active ? ' live' : ''))); row.append(status);
    const actions = el('td'); actions.append(button('Abrir gravação', () => open(entry.id))); row.append(actions); $('recordings').append(row);
  }
}
on('refresh', 'click', loadCatalog); on('library', 'change', loadCatalog); on('search', 'input', renderCatalog); on('sort', 'change', renderCatalog);
on('selectAll','change',()=>{for(const input of document.querySelectorAll('.row-selection:not(:disabled)')){input.checked=$('selectAll').checked;input.checked?state.selected.add(input.dataset.id):state.selected.delete(input.dataset.id);}$('deleteSelected').disabled=state.selected.size===0;});
on('deleteSelected','click',()=>{const entries=state.entries.filter(entry=>state.selected.has(entry.id));if(!entries.length)return;editor('Eliminar gravações selecionadas',parent=>{parent.append(el('p','As gravações seguintes serão movidas para a área de recuperação.','muted'));const list=el('ul');for(const entry of entries)list.append(el('li',entry.name));parent.append(list);},async()=>{let removed=0;try{const documents=await Promise.all(entries.map(entry=>api(`/libraries/${state.library}/${entry.id}`)));for(let i=0;i<entries.length;i++){await api(`/libraries/${state.library}/${entries[i].id}/delete`,'POST',{name:documents[i].name,revision:documents[i].revision});removed++;}}catch(error){throw Error(`${removed} de ${entries.length} gravações removidas. ${error.message}`);}finally{await loadCatalog();}notice('Gravações movidas para a área de recuperação.');});});
on('resetLayout','click',()=>{layout.reset();notice('Disposição predefinida reposta.');});
on('workspaceSettings','click',async()=>{const paths=await api('/workspace');let recordings,extracted;editor('Localizações das gravações',parent=>{parent.append(el('p','Escolha pastas existentes no computador onde o gestor está a executar.','muted'));recordings=field(parent,'Pasta de gravações',paths.recordingsPath);extracted=field(parent,'Pasta de extrações',paths.extractedRecordingsPath);},async()=>{await api('/workspace','PUT',{recordingsPath:recordings.value,extractedRecordingsPath:extracted.value});await loadCatalog();notice('Localizações guardadas.');});});
on('trash','click',async()=>{const entries=await api(`/libraries/${state.library}/trash`);editor('Recuperar gravações',parent=>{if(!entries.length)parent.append(el('p','Não existem gravações para recuperar.','muted'));for(const entry of entries){const row=el('div',undefined,'job');row.append(el('span',entry.name),button('Recuperar',async()=>{await api(`/libraries/${state.library}/restore/${entry.ticket}`,'POST',{});$('editor').close();await loadCatalog();notice('Gravação recuperada.');}));parent.append(row);}},async()=>{});});

/** Loads recording documents and media tracks into the playback workspace. */
async function open(id) {
  await stopAnalysis(); player.close(); plots.disconnect(); notice('A abrir a gravação…');
  state.id = id; state.detail = await api(endpoint()); state.parts = []; state.zoom = 1; state.rangeStart = 0;
  const tracks = await api(endpoint('/tracks')); state.tracks = tracks;
  $('catalogView').hidden = true; $('playerView').hidden = false; $('recordingName').textContent = state.detail.name;
  $('recordingInfo').textContent = [state.detail.metadata.StartTime ? new Date(state.detail.metadata.StartTime).toLocaleString('pt-PT') : '', state.detail.metadata.Mode, state.detail.active ? 'Gravação em curso · consulta' : ''].filter(Boolean).join(' · ');
  $('mediaGrid').replaceChildren(); $('audioElements').replaceChildren();
  let camera = 0;
  for (const track of tracks) {
    const media = document.createElement(track.kind === 'audio' ? 'audio' : 'video'); media.preload = 'auto'; media.playsInline = true; media.muted = true; media.controls = false;
    track.element = media; track.current = -1;
    media.addEventListener('error', () => { if (media.error && media.currentSrc) player.onError(`Não foi possível abrir ${track.name}. Verifique o formato e a disponibilidade do ficheiro.`); });
    if (track.kind === 'video') { const container = el('div', undefined, 'camera'); container.append(media, el('span', track.name)); container.addEventListener('dblclick', () => container.classList.toggle('expanded')); $('mediaGrid').append(container); track.primary = camera++ === 0; }
    else $('audioElements').append(media);
  }
  $('noVideo').hidden = camera > 0; $('mediaGrid').hidden = camera === 0;
  const mediaDuration = Math.max(0, ...tracks.map(t => t.parts.reduce((sum,p) => sum + p.duration, 0)));
  player.load(tracks, finite(state.detail.metadata.DurationSeconds) || mediaDuration);
  const p = state.detail.preferences;
  $('offset').value = p.AudioOffsetMs || 0; $('channel').value = p.SpectrumChannel || 'L'; $('gain').value = p.MixSensorGainDb ?? 0; $('cameraGain').value = p.MixCameraGainDb ?? 0;
  $('plotGain').value = p.WaveformGain || 1; $('low').value = p.WebLowHz || 0; $('high').value = p.WebHighHz || 20000;
  const filters=state.detail.filters||{};
  for(const [id,key]of Object.entries({filterEnabled:'Enabled',filterL:'FilterL',filterR:'FilterR',highPass:'HighPass',bandPass:'BandPass',notch:'Notch'}))$(id).checked=!!filters[key];
  for(const [id,key]of Object.entries({cutoff:'Cutoff',low:'Low',high:'High',filterRpm:'RPM',harmonics:'Harmonics',notchWidth:'Width'}))if(filters[key]!=null)$(id).value=filters[key];
  $('audioSource').value = !tracks.some(t => t.kind === 'audio') ? 'camera' : p.Source === 'C' ? 'camera' : p.Source === 'T' ? 'mixed' : 'external';
  player.offset = finite($('offset').value); $('partEnd').value = player.duration.toFixed(3); $('partName').value = state.detail.name + '_parte_01';
  $('applyAlignment').checked=!!p.WebBlockAlignmentEnabled&&!!state.detail.alignment;player.alignment=$('applyAlignment').checked?state.detail.alignment.Blocks:[];
  $('mediaStatus').textContent = 'Duplo clique numa câmara para ampliar. Os gráficos acompanham o áudio durante a reprodução.';
  for (const name of ['rename','delete','addEvent','editContext','extract','align','savePreferences']) $(name).disabled = state.detail.active;

  /** Builds the searchable event list and its playback and editing actions. */
  renderEvents(); renderParts(); renderFiles(); renderAnalysis(); tick(0); notice('Gravação aberta.');
}
on('back', 'click', async () => { await stopAnalysis(); player.close(); plots.disconnect(); $('playerView').hidden = true; $('catalogView').hidden = false; state.detail = null; await loadCatalog(); });
on('play', 'click', async () => {
  if (player.playing) { player.pause(); await analysisUpdate(); return; }
  if (!plots.nodes.length) await plots.initialize(state.tracks.filter(t => t.kind === 'audio' || t.primary));

  /** Applies current listening, graph, and synchronization settings. */
  settingsChanged(); await player.play(); await analysisUpdate();
});
on('playTop','click',()=>$('play').click());
on('stop', 'click', async () => { player.pause(); player.seek(0); await analysisUpdate(); });
on('speed', 'change', () => player.setSpeed(Number($('speed').value)));
on('cameraLayout', 'change', () => $('mediaGrid').classList.toggle('vertical', $('cameraLayout').value === 'vertical'));
on('fullScreen', 'click', () => document.fullscreenElement ? document.exitFullscreen() : $('mediaGrid').requestFullscreen());
for (const id of ['audioSource','channel','gain','cameraGain','offset','plotGain','low','high','flutes','filterEnabled','filterL','filterR','highPass','bandPass','notch','cutoff','filterRpm','harmonics','notchWidth']) on(id, 'change', settingsChanged);

/** Collects filter settings using the established v366 persistence field names. */
function filterSettings(){return {Enabled:$('filterEnabled').checked,FilterL:$('filterL').checked,FilterR:$('filterR').checked,HighPass:$('highPass').checked,BandPass:$('bandPass').checked,Notch:$('notch').checked,Low:finite($('low').value),High:finite($('high').value),Cutoff:finite($('cutoff').value),RPM:finite($('filterRpm').value),Harmonics:finite($('harmonics').value),Width:finite($('notchWidth').value)};}
on('useProgrammedRpm','click',()=>{const rpm=project(player.position).Parameters?.SpindleSpeed?.ProgrammedRpm;if(!rpm)throw Error('O contexto não contém uma rotação programada válida.');$('filterRpm').value=rpm;settingsChanged();});

/** Applies current listening, graph, and synchronization settings. */
function settingsChanged() {
  if (finite($('low').value) >= finite($('high').value)) throw Error('A frequência mínima deve ser inferior à máxima.');
  const filters=filterSettings();
  if(filters.Enabled&&(!filters.FilterL&&!filters.FilterR||!filters.HighPass&&!filters.BandPass&&!filters.Notch))throw Error('Escolha um filtro e pelo menos um canal.');
  if(filters.Enabled&&filters.Notch&&(filters.RPM<=0||filters.Width<=0||filters.Harmonics<1||filters.Harmonics>100))throw Error('Corrija os parâmetros de rotação e harmónicas.');
  const settings = { source: $('audioSource').value, channel: $('channel').value, gain: finite($('gain').value), cameraGain: finite($('cameraGain').value), plotGain: Math.max(1, finite($('plotGain').value)), low: Math.max(0, finite($('low').value)), high: Math.max(1,finite($('high').value)), flutes: Math.max(1,finite($('flutes').value)),filters };
  plots.configure(settings); player.offset = finite($('offset').value);
  player.alignment=$('applyAlignment').checked?(state.detail.alignment?.Blocks||[]):[];player.sync(true);
}
on('applyAlignment','change',()=>{if($('applyAlignment').checked&&!state.detail.alignment){$('applyAlignment').checked=false;throw Error('Analise o alinhamento antes de ativar a correção por blocos.');}settingsChanged();});
on('alignmentReport','click',()=>{const report=state.detail.alignment;if(!report)throw Error('Ainda não existe um alinhamento válido para esta gravação.');editor('Alinhamento do áudio por blocos',parent=>{const table=el('table'),head=el('tr');for(const name of ['Bloco','Início','Duração','Desfasamento','Estado'])head.append(el('th',name));table.append(head);for(const block of report.Blocks){const row=el('tr');for(const value of [block.Block,time(block.Start),time(block.Duration),block.OffsetMs+' ms',block.Status])row.append(el('td',String(value)));table.append(row);}parent.append(table);},async()=>{});});

/** Writes recording changes using the expected document revision. */
async function save(kind, payload) { const result = await api(endpoint('/' + kind), 'PUT', { revision: state.detail.revision, payload }); state.detail.revision = result.revision; }
on('savePreferences', 'click', async () => {

  /** Applies current listening, graph, and synchronization settings. */
  settingsChanged(); await save('preferences', { AudioOffsetMs: finite($('offset').value), SpectrumChannel: $('channel').value, MixSensorGainDb: finite($('gain').value), MixCameraGainDb: finite($('cameraGain').value), WaveformGain: finite($('plotGain').value), Source: $('audioSource').value === 'camera' ? 'C' : $('audioSource').value === 'mixed' ? 'T' : state.tracks.some(t=>t.kind==='video')?'S':'A', WebLowHz: finite($('low').value), WebHighHz: finite($('high').value) });await save('filters',filterSettings());await save('preferences',{WebBlockAlignmentEnabled:document.getElementById('applyAlignment').checked}); notice('Preferências e filtros guardados nesta gravação.');
});

/** Computes the currently visible zoomed timeline interval. */
function range() { const span = player.duration / state.zoom; const start = Math.min(Math.max(0,state.rangeStart),Math.max(0,player.duration-span)); return { start, end: start + span, span }; }

/** Updates the player clock, timeline, and projected context display. */
function tick(position) {
  if (!state.detail) return;
  $('clock').textContent = `${time(position)} / ${time(player.duration)}`;
  const r = range();
  if (player.playing && (position < r.start || position > r.end)) state.rangeStart = Math.max(0, position-r.span/4);
  const view = range(); $('seek').min = view.start; $('seek').max = view.end; $('seek').value = position;
  if (document.activeElement !== $('seekTime')) $('seekTime').value = time(position);
  $('rangeLabel').textContent = state.zoom === 1 ? 'Toda a gravação' : `Zoom ${state.zoom}× · ${time(view.start)} — ${time(view.end)}`;

  /** Draws event markers, quality intervals, and the shared playback cursor. */
  drawTimeline();
  if(state.analysis){const snapshots=state.detail.projections||[];let low=0,high=snapshots.length-1;while(low<high){const middle=Math.ceil((low+high)/2);if(snapshots[middle].position<=position)low=middle;else high=middle-1;}if(state.analysisProjection!==low){state.analysisProjection=low;safe(analysisUpdate)();}}
  if (performance.now() - (tick.contextAt || 0) > 350) { renderContext(project(position)); tick.contextAt = performance.now(); }
}

/** Draws event markers, quality intervals, and the shared playback cursor. */
function drawTimeline() {
  const canvas = $('timeline'), ctx=canvas.getContext('2d'), r=range(); ctx.clearRect(0,0,canvas.width,canvas.height);
  const events = [...state.detail.events].filter(e=>e.occurrence==='QualityClassificationChanged'||e.event_changes?.quality).sort((a,b)=>a.timestamp_seconds-b.timestamp_seconds);
  let start=0,quality=0;
  for(const event of [...events,{timestamp_seconds:player.duration,quality:0}]) { const end=event.timestamp_seconds; const a=Math.max(r.start,start),b=Math.min(r.end,end); if(b>a) {ctx.fillStyle=colors[quality]||colors[0];ctx.globalAlpha=.26;ctx.fillRect((a-r.start)/r.span*canvas.width,0,(b-a)/r.span*canvas.width,canvas.height);ctx.globalAlpha=1;}start=end;quality=qualityNumber(event.quality); }
  for(const event of state.detail.events) if(event.timestamp_seconds>=r.start&&event.timestamp_seconds<=r.end) {const x=(event.timestamp_seconds-r.start)/r.span*canvas.width;ctx.fillStyle='#4d7786';ctx.fillRect(x,canvas.height-18,2,18);}
  ctx.fillStyle='#007f76';ctx.fillRect((player.position-r.start)/(r.span||1)*canvas.width,0,3,canvas.height);
}
on('seek','input',()=>player.seek(Number($('seek').value))); on('seek','change',analysisUpdate);
on('goTime','click',async()=>{player.seek(parseTime($('seekTime').value));await analysisUpdate();});
on('zoomIn','click',()=>{state.zoom=Math.min(128,state.zoom*2);state.rangeStart=Math.max(0,player.position-player.duration/state.zoom/4);tick(player.position);});
on('zoomOut','click',()=>{state.zoom=Math.max(1,state.zoom/2);state.rangeStart=Math.max(0,player.position-player.duration/state.zoom/4);tick(player.position);});
on('zoomReset','click',()=>{state.zoom=1;state.rangeStart=0;tick(player.position);});
$('timeline').addEventListener('mousemove',event=>{const rect=$('timeline').getBoundingClientRect(),r=range();$('timeline').title=time(r.start+(event.clientX-rect.left)/rect.width*r.span);});

/** Resolves a quality enum using the canonical contract options returned by the server. */
function qualityNumber(value) { return state.options.qualities?.find(option=>option.id===value||String(option.value)===String(value))?.value??0; }

/** Selects the applicable server-projected context without repeating domain rules in the browser. */
function projected(seconds){
  const snapshots=state.detail.projections||[];if(!snapshots.length)return {context:structuredClone(state.detail.contexts[0]?.context||{}),contract:{}};
  let low=0,high=snapshots.length-1;while(low<high){const middle=Math.ceil((low+high)/2);if(snapshots[middle].position<=seconds)low=middle;else high=middle-1;}
  const index=low;while(low>0&&!snapshots[low].context)low--;const value=structuredClone(snapshots[low]);
  const merge=(target,changes)=>{for(const[key,item]of Object.entries(changes||{})){if(item&&typeof item==='object'&&!Array.isArray(item)&&target[key]&&typeof target[key]==='object')merge(target[key],item);else target[key]=structuredClone(item);}};
  for(let item=low+1;item<=index;item++){merge(value.context,snapshots[item].contextChanges);merge(value.contract,snapshots[item].contractChanges);}value.index=index;return value;
}

/** Selects the applicable server-projected context without repeating domain rules in the browser. */
function project(seconds) { return projected(seconds).context; }

/** Displays the current machining context in the recording sidebar. */
function renderContext(context) {
  const list=el('dl',undefined,'context-lines');
  const values=[['Máquina',context.Machine],['Operador',context.Operator],['Obra / peça',[context.Work,context.Part].filter(Boolean).join(' / ')],['Operação',context.Operation],['Estratégia',context.Strategy],['Ferramenta',context.Tool?.Tool],['Rotação',context.Parameters?.SpindleSpeed?.AdjustedRpm],['Avanço',context.Parameters?.FeedRate?.AdjustedMmPerMin],['Estado',context.MachineState],['Atividade',context.MachineActivity],['Qualidade',context.QualityClassification===undefined?'':qualities[qualityNumber(context.QualityClassification)]]];
  for(const [name,value] of values) {const line=el('div',undefined,'context-line');line.append(el('dt',name),el('dd',value==null||value===''?'—':String(value)));list.append(line);} $('currentContext').replaceChildren(list);
}

/** Resolves the localized label associated with a contract occurrence. */
function occurrenceName(value) { return state.options.occurrences?.find(o=>o.id===value)?.label||value||'Evento'; }

/** Builds the searchable event list and its playback and editing actions. */
function renderEvents() {
  $('events').replaceChildren();const query=$('eventSearch').value.toLowerCase();
  const events=[...state.detail.events].sort((a,b)=>a.timestamp_seconds-b.timestamp_seconds||String(a.created_at_utc).localeCompare(String(b.created_at_utc))||a.id.localeCompare(b.id));
  for(const event of events) {
    if(!`${occurrenceName(event.occurrence)} ${event.observations} ${JSON.stringify(event.value)}`.toLowerCase().includes(query))continue;
    const row=el('tr');row.addEventListener('dblclick',()=>player.seek(event.timestamp_seconds));
    const context=projected(event.timestamp_seconds).contract;
    const statusLabel=(options,value)=>options?.find(option=>option.value===Number(value)||option.id===value)?.label??String(value??'');
    const machineState=statusLabel(state.options.states,context.machineState),machineActivity=statusLabel(state.options.activities,context.machineActivity);
    const q=qualityNumber(event.quality),quality=el('td');const dot=el('span',undefined,'quality');dot.style.backgroundColor=colors[q];quality.append(dot,document.createTextNode(qualities[q]));
    row.append(el('td',time(event.timestamp_seconds)),el('td',occurrenceName(event.occurrence)),el('td',typeof event.value==='object'?JSON.stringify(event.value):String(event.value??'')),quality,el('td',machineState),el('td',machineActivity),el('td',event.observations||''));
    const actions=el('td');actions.append(button('Ir',()=>player.seek(event.timestamp_seconds)));
    if(!state.detail.active)actions.append(button('Editar',()=>editEvent(event)),button('Eliminar',()=>removeEvent(event),'mini danger'));
    row.append(actions);$('events').append(row);
  }

  /** Draws event markers, quality intervals, and the shared playback cursor. */
  drawTimeline();
}
on('eventSearch','input',renderEvents);
let editorSave;

/** Opens a paused recording editor with guarded save behavior. */
function editor(title, build, saveAction) {player.pause();$('editorTitle').textContent=title;$('editorFields').replaceChildren();$('editorError').textContent='';build($('editorFields'));editorSave=saveAction;$('editor').showModal();}
on('closeEditor','click',()=>$('editor').close());on('cancelEditor','click',()=>$('editor').close());
on('editorForm','submit',async event=>{event.preventDefault();const submit=$('editorForm').querySelector('button[type=submit],button.primary');submit.disabled=true;try{await editorSave();$('editor').close();}catch(error){$('editorError').textContent=error.message;}finally{submit.disabled=false;}});

/** Creates a labeled editor control while preserving existing enum values. */
function field(parent,title,value,type='text',options) {const label=el('label',title);let input;
  if(options){input=el('select');for(const option of options){const o=el('option',option.label??option.id);o.value=option.id;input.append(o);}input.value=String(options.find(option=>String(option.id).toLowerCase()===String(value??'').toLowerCase())?.id??value??'');}
  else{input=el(type==='textarea'?'textarea':'input');if(type!=='textarea')input.type=type;input.value=value??'';if(type==='number'){input.step='any';input.min='0';}}
  label.append(input);parent.append(label);return input;
}

/** Edits one occurrence without discarding unrelated legacy annotation fields. */
function editEvent(old) {
  const data=old?structuredClone(old):{id:crypto.randomUUID(),timestamp_seconds:player.position,quality:0,machine_state:'',observations:'',created_at_utc:new Date().toISOString(),occurrence:'QualityClassificationChanged',value:0};
  let controls,structuredValue,structuredReaders;

  /** Opens a paused recording editor with guarded save behavior. */
  editor(old?'Editar evento':'Adicionar evento',parent=>{
    const grid=el('div',undefined,'editor-grid');parent.append(grid);
    controls={time:field(grid,'Instante (s)',data.timestamp_seconds,'number'),occurrence:field(grid,'Ocorrência',data.occurrence,'select',state.options.occurrences),quality:field(grid,'Qualidade',qualityNumber(data.quality),'select',qualities.map((label,id)=>({label,id}))),value:field(grid,'Valor',typeof data.value==='object'?JSON.stringify(data.value):data.value),observations:field(grid,'Observações',data.observations,'textarea')};
    controls.observations.parentElement.className='wide';
    controls.quality.parentElement.hidden=true;
    const hint=el('p','Ajustes em percentagem; rotação em RPM; avanço em mm/min. Nas trocas e medições, preencha os dados da ferramenta.','muted small wide');grid.append(hint);
    controls.structured=el('div',undefined,'wide');grid.append(controls.structured);
    const update=()=>{const occurrence=controls.occurrence.value;const options=occurrence==='QualityClassificationChanged'?qualities.map((label,id)=>({label,id})):occurrence==='MachineStateChanged'?state.options.states:occurrence==='MachineActivityChanged'?state.options.activities:null;
      const prior=controls.value;let replacement;
      if(options) replacement=field(el('div'),'Valor',data.value,'select',options);else replacement=field(el('div'),'Valor',typeof data.value==='object'?JSON.stringify(data.value):data.value);
      prior.replaceWith(replacement);controls.value=replacement;
      replacement.disabled=['ExecutionStarted','ExecutionCompleted','ExecutionAborted','AlarmRaised','AlarmCleared'].includes(occurrence);
      controls.structured.replaceChildren();structuredValue=null;structuredReaders=null;
      const structured=['ToolChange','ToolMeasurement','ContextChanged'].includes(occurrence);
      replacement.parentElement.hidden=structured;
      if(structured){
        const current=projected(data.timestamp_seconds).contract;
        structuredValue=data.value&&typeof data.value==='object'?structuredClone(data.value):Object.fromEntries(state.options.contextFields.filter(field=>field.canPatch&&(occurrence==='ContextChanged'||field.name.startsWith('tool'))).map(field=>[field.name,current[field.name]??null]));
        structuredReaders=contextFields(controls.structured,structuredValue);
      }
    };controls.occurrence.addEventListener('change',update);update();
  },async()=>{
    data.timestamp_seconds=Number(controls.time.value);if(!Number.isFinite(data.timestamp_seconds)||data.timestamp_seconds<0||data.timestamp_seconds>player.duration)throw Error('O instante deve estar dentro da gravação.');
    data.occurrence=controls.occurrence.value;data.quality=Number(controls.quality.value);data.observations=controls.observations.value;
    const raw=controls.value.value;
    if(controls.value.disabled){
      if(['ExecutionCompleted','ExecutionAborted'].includes(data.occurrence)&&(!old||old.occurrence!==data.occurrence)){
        data.value=null;
      }else if(data.occurrence==='ExecutionStarted'&&(!old||old.occurrence!==data.occurrence)){
        data.value=structuredClone(projected(data.timestamp_seconds).contract);
        data.value.machineState=data.occurrence==='ExecutionStarted'?2:1;
        data.value.machineActivity=data.occurrence==='ExecutionStarted'?3:1;
      }else data.value=old?.value??null;
    }else if(['MachineStateChanged','MachineActivityChanged'].includes(data.occurrence))data.value=raw;
    else if(structuredReaders){structuredReaders.forEach(read=>read());data.value=structuredValue;}
    else{data.value=Number(raw);if(!Number.isFinite(data.value)||data.value<0)throw Error('Introduza um valor numérico não negativo.');}
    if(data.occurrence==='QualityClassificationChanged')data.quality=qualityNumber(data.value);
    data.event_changes={...(data.event_changes||{}),quality:data.occurrence==='QualityClassificationChanged',machine_state:data.occurrence==='MachineStateChanged'};
    if(data.occurrence==='MachineStateChanged')data.machine_state=data.value;
    const items=state.detail.events.filter(e=>e.id!==data.id);items.push(data);
    await save('events',{events:items,duration:player.duration});await reloadData();notice('Evento guardado.');
  });
}

/** Reloads recording documents after a successful edit. */
async function reloadData() {state.detail=await api(endpoint());renderEvents();renderContext(project(player.position));}

/** Confirms and persists the removal of one recording occurrence. */
async function removeEvent(event) {if(!confirm(`Eliminar o evento «${occurrenceName(event.occurrence)}» em ${time(event.timestamp_seconds)}?`))return;await save('events',{events:state.detail.events.filter(e=>e.id!==event.id),duration:player.duration});await reloadData();}
on('addEvent','click',()=>editEvent());

/** Builds a structured context editor using shared enum choices. */
function contextFields(parent,object,path='') {
  const grid=path?parent:el('div',undefined,'editor-grid');if(!path)parent.append(grid);const inputs=[];
  for(const [name,value]of Object.entries(object)){
    if(value&&typeof value==='object'&&!Array.isArray(value)){const section=el('div',undefined,'editor-section');section.append(el('h3',labels[name]||name));grid.append(section);inputs.push(...contextFields(grid,value,path+name+'.'));continue;}
    const domain=state.options.contextFields?.find(field=>field.name===name);
    const numeric=domain?domain.kind==='number':typeof value==='number'||['HeightMm','DiameterMm','CornerRadiusMm','Flutes','RemainingUsePercent','UsageTimeAtProgramStartMinutes','StkXY','StkZ','IncXY','IncZ','ProgrammedRpm','AdjustmentPercent','AdjustedRpm','ProgrammedMmPerMin','AdjustedMmPerMin'].includes(name);
    const choices=domain?.values||state.options.contextEnums?.[name];
    const enums=choices?[{id:'',label:'Não indicado'},...choices]:undefined;
    const displayedValue=domain?.kind==='enum'?(choices.find(option=>option.value===value||option.id===value)?.id??value):value;
    if(enums&&displayedValue&&!enums.some(option=>option.id===displayedValue))enums.push({id:displayedValue,label:displayedValue});
    const control=field(grid,labels[name]||labels[name.charAt(0).toUpperCase()+name.slice(1)]||name,Array.isArray(displayedValue)?JSON.stringify(displayedValue):displayedValue,numeric?'number':name==='Notes'||name==='notes'?'textarea':'text',enums);
    inputs.push(()=>{object[name]=numeric?(control.value===''?null:Number(control.value)):domain?.kind==='enum'&&control.value===''?null:Array.isArray(value)?JSON.parse(control.value):control.value;});
  }return inputs;
}
on('editContext','click',()=>{const contexts=structuredClone(state.detail.contexts);let read;

  /** Opens a paused recording editor with guarded save behavior. */
  editor('Contexto inicial da gravação',parent=>{read=contextFields(parent,contexts[0].context);},async()=>{read.forEach(fn=>fn());await save('contexts',{contexts,duration:player.duration});await reloadData();notice('Contexto inicial guardado.');});
});
on('settings','click',()=>{document.querySelector('.context-card').scrollIntoView({behavior:'smooth',block:'center'});$('audioSource').focus();});
on('rename','click',()=>{let input;editor('Renomear gravação',parent=>input=field(parent,'Nome da pasta',state.detail.name),async()=>{const result=await api(endpoint('/rename'),'POST',{name:input.value,revision:state.detail.revision});state.id=result.id;state.detail.name=input.value;$('recordingName').textContent=input.value;notice('Gravação renomeada.');});});
on('delete','click',()=>{let input;const name=state.detail.name;editor('Eliminar gravação',parent=>{parent.append(el('p','A gravação será retirada da lista e movida para a pasta de recuperação. Escreva o nome para confirmar.','muted'));input=field(parent,'Nome da gravação', '');},async()=>{await stopAnalysis();player.close();plots.disconnect();const result=await api(endpoint('/delete'),'POST',{name:input.value,revision:state.detail.revision});$('playerView').hidden=true;$('catalogView').hidden=false;state.detail=null;await loadCatalog();notice(`Gravação «${name}» removida. Pode recuperá-la na biblioteca.`);});});
for(const tab of document.querySelectorAll('[data-tab]'))tab.addEventListener('click',()=>{for(const b of document.querySelectorAll('[data-tab]'))b.classList.toggle('active',b===tab);for(const name of ['events','extraction','analysis','files'])$(name+'Tab').hidden=name!==tab.dataset.tab;});
on('markStart','click',()=>{$('partStart').value=player.position.toFixed(3);notice('Início do intervalo marcado.');});on('markEnd','click',()=>{$('partEnd').value=player.position.toFixed(3);notice('Fim do intervalo marcado.');});

/** Displays extraction intervals and their independent initial contexts. */
function renderParts() {$('parts').replaceChildren();state.parts.forEach((part,index)=>{const row=el('tr');row.append(el('td',part.Name),el('td',time(part.Start)),el('td',time(part.End)),el('td',time(part.End-part.Start)));const actions=el('td');actions.append(button('Contexto',()=>{let read;editor('Contexto da extração',parent=>read=contextFields(parent,part.Context),()=>read.forEach(fn=>fn()));}),button('Retirar',()=>{state.parts.splice(index,1);renderParts();},'mini danger'));row.append(actions);$('parts').append(row);});}
on('addPart','click',()=>{const Start=Number($('partStart').value),End=Number($('partEnd').value),Name=$('partName').value.trim();if(!Name||!Number.isFinite(Start)||!Number.isFinite(End)||Start<0||End<=Start||End>player.duration)throw Error('Defina um nome e um intervalo válido dentro da gravação.');if(state.parts.some(p=>p.Name===Name))throw Error('Já existe um intervalo com esse nome.');state.parts.push({Name,Start,End,Context:project(Start)});$('partName').value=state.detail.name+'_parte_'+String(state.parts.length+1).padStart(2,'0');renderParts();});
on('clearParts','click',()=>{state.parts=[];renderParts();});
on('extract','click',async()=>{if(!state.parts.length)throw Error('Adicione pelo menos um intervalo.');await api(endpoint('/jobs/extract'),'POST',{revision:state.detail.revision,payload:{parts:state.parts,duration:player.duration,offsetMs:finite($('offset').value),includeEvents:$('includeEvents').checked,alignmentEnabled:$('applyAlignment').checked}});await refreshJobs();notice('Extração iniciada. Pode acompanhar o estado em Processamento.');});
on('align','click',async()=>{const job=await api(endpoint('/jobs/align'),'POST',{revision:state.detail.revision,payload:{}});state.alignmentJob=job.id;await refreshJobs();notice('Análise de alinhamento iniciada.');});

/** Lists available recording documents and media downloads. */
function renderFiles() {$('files').replaceChildren();const names=['metadata.json',...(state.detail.events.length?['events.json']:[]),'contexts.json','playback.json'];for(const track of state.tracks)for(const part of track.parts)names.push(part.name);for(const name of names){const a=el('a',name);a.href='/api'+endpoint('/download/'+encodeURIComponent(name));a.download=name;$('files').append(a);}}

/** Refreshes the state and cancellation actions of queued recording work. */
async function refreshJobs(){const jobs=await api('/jobs');$('jobsCard').hidden=!jobs.length;$('jobs').replaceChildren();for(const job of jobs){if(job.id===state.alignmentJob&&job.state==='completed'){state.alignmentJob=null;await reloadData();}const row=el('div',undefined,'job'),text=el('div');text.append(el('strong',job.kind==='extract'?'Extração de gravações':'Alinhamento do áudio'));const names={queued:'Em espera',running:'A processar',completed:'Concluído',failed:'Falhou',cancelled:'Cancelado'};text.append(el('p',(names[job.state]||job.state)+' · '+(job.progress||0)+'%','job-state'));if(job.message)text.append(el('p',job.message));if(job.result?.names)text.append(el('p',job.result.names.join(', ')));else if(job.result?.Blocks)text.append(el('p',job.result.Blocks.length+' blocos analisados'));row.append(text);if(['queued','running'].includes(job.state))row.append(button('Cancelar',async()=>{await api('/jobs/'+job.id+'/cancel','POST',{});await refreshJobs();}));$('jobs').append(row);}}
on('refreshJobs','click',refreshJobs);
setInterval(()=>{if(!$('workspace').hidden)safe(refreshJobs)();},4000);
// Analysis lifecycle is server-owned; browser updates are non-blocking and never pause playback.

/** Builds the analysis controls for the selected recording. */
function renderAnalysis(){renderAnalysisPanel();}

/** Configures the Service connection and manager-owned RTSP publication settings. */
function renderAnalysisPanel(){
  const parent=$('analysisContent');parent.replaceChildren();const grid=el('div',undefined,'analysis-grid');parent.append(grid);
  const cached=JSON.parse(localStorage.getItem('mm-analysis-settings')||'{}');
  const controls={host:field(grid,'Servidor MachiningMonitor.Service',cached.host||'localhost'),port:field(grid,'Porta HTTPS do serviço',cached.port||7443,'number'),machineId:field(grid,'MachineId (GUID)',state.detail.contexts[0]?.context?.MachineId||cached.machineId||''),broadcastHost:field(grid,'Nome/IP deste gestor acessível pelo Analyzer',cached.broadcastHost||location.hostname),broadcastPort:field(grid,'Porta de emissão RTSP',cached.broadcastPort||8555,'number'),certificateSha256:field(grid,'SHA-256 do certificado do serviço (opcional)',cached.certificateSha256||''),apiKey:field(grid,'Chave de acesso à API do serviço','','password')};
  const status=el('p','Análise desativada.','analysis-status');status.id='analysisStatus';parent.append(status);
  const actions=el('div',undefined,'toolbar analysis-actions');actions.append(button('Ativar análise',async()=>{
    if(!plots.nodes.length)await plots.initialize(state.tracks.filter(track=>track.kind==='audio'||track.primary));settingsChanged();
    const settings=Object.fromEntries(Object.entries(controls).map(([name,input])=>[name,input.value]));settings.port=Number(settings.port);settings.broadcastPort=Number(settings.broadcastPort);const {apiKey,...preferences}=settings;localStorage.setItem('mm-analysis-settings',JSON.stringify(preferences));
    state.analysis=await api(endpoint('/analysis'),'POST',{...settings,position:player.position,paused:!player.playing,source:$('audioSource').value,offsetMs:finite($('offset').value),audioRate:plots.context.sampleRate});
    try{await connectAudioStream();await plots.startCapture(data=>{const socket=state.audioSocket;if(socket?.readyState===WebSocket.OPEN){if(socket.bufferedAmount>262144){notice('A emissão de áudio não está a acompanhar o leitor. A análise será desativada.','error');safe(stopAnalysis)();}else socket.send(data);}});await analysisUpdate();}
    catch(error){await stopAnalysis();throw error;}
    status.textContent='Sessão criada. A reprodução continua independentemente da disponibilidade da IA.';
  },'primary'),button('Desativar análise',async()=>{await stopAnalysis();status.textContent='Análise desativada.';}));parent.append(actions);
  parent.append(el('p','Apenas o serviço comunica com o módulo de IA. Configure no serviço a fonte de áudio gravado com o endereço RTSP deste gestor. As credenciais têm validade de 3 dias com renovação automática. A chave da API não é guardada no navegador.','muted small'));
}

/** Sends the current player snapshot without waiting for an Analyzer response. */
async function analysisUpdate(){if(!state.analysis)return;const current=state.analysis;await api('/analysis/'+current.id+'/position','POST',{position:player.position,paused:!player.playing,speed:player.speed,context:project(player.position)});}

/** Explicitly stops the browser-owned analysis session through the manager API. */
async function stopAnalysis(){plots.stopCapture();const socket=state.audioSocket;state.audioSocket=null;if(socket)socket.close();if(!state.analysis)return;const id=state.analysis.id;state.analysis=null;await api('/analysis/'+id+'/stop','POST',{});}

/** Opens the same-origin encrypted audio feed, independently of Service control acknowledgments. */
async function connectAudioStream(){
  const id=state.analysis?.id;if(!id||state.audioSocket?.readyState===WebSocket.OPEN||state.audioSocket?.readyState===WebSocket.CONNECTING)return;
  const socket=new WebSocket(`wss://${location.host}/api/analysis/${id}/audio`);state.audioSocket=socket;

  socket.onclose=()=>{if(state.analysis?.id===id)setTimeout(()=>{if(state.analysis?.id===id)safe(connectAudioStream)();},1000);};
  await new Promise((resolve,reject)=>{socket.onopen=resolve;socket.onerror=()=>reject(Error('Não foi possível iniciar a emissão de áudio do leitor.'));});
}
setInterval(()=>{const id=state.analysis?.id;if(id)safe(async()=>{try{await analysisUpdate();if(state.analysis?.id!==id)return;const status=await api('/analysis/'+id);if(state.analysis?.id===id&&$('analysisStatus'))$('analysisStatus').textContent=status.message||status.state;}catch(error){if(state.analysis?.id===id)throw error;}})();},2000);
window.addEventListener('keydown',event=>{if(!state.detail||$('editor').open||['INPUT','SELECT','TEXTAREA'].includes(document.activeElement.tagName))return;if(event.code==='Space'){event.preventDefault();$('play').click();}if(event.code==='ArrowLeft'){event.preventDefault();player.seek(player.position-5);}if(event.code==='ArrowRight'){event.preventDefault();player.seek(player.position+5);}});
safe(async()=>{await connect();})();
window.addEventListener('pagehide',()=>{if(state.analysis)fetch('/api/analysis/'+state.analysis.id+'/stop',{method:'POST',headers:{'Content-Type':'application/json','X-RecordingManager':'1'},body:'{}',keepalive:true}).catch(()=>{});});
