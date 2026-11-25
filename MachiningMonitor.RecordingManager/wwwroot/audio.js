/** Draws Web audio waveform, frequency spectrum, and spectrogram views. */
export class AudioPlots {

  /** Initializes the component state and its playback callbacks. */
  constructor(canvases, report) { this.canvases = canvases; this.report = report; this.nodes = []; this.running = false;this.resizeObserver=new ResizeObserver(entries=>{for(const entry of entries)this.fitCanvas(entry.target);});for(const canvas of Object.values(canvases))this.resizeObserver.observe(canvas); }

  /** Matches plot backing pixels to their actual viewport size while preserving existing history. */
  fitCanvas(canvas){
    const rect=canvas.getBoundingClientRect(),ratio=devicePixelRatio||1;if(rect.width<1||rect.height<1)return;
    const width=Math.round(rect.width*ratio),height=Math.round(rect.height*ratio);if(canvas.width===width&&canvas.height===height)return;
    const previous=document.createElement('canvas');previous.width=canvas.width;previous.height=canvas.height;previous.getContext('2d').drawImage(canvas,0,0);
    canvas.width=width;canvas.height=height;canvas.getContext('2d').drawImage(previous,0,0,width,height);
  }

  /** Preserves narrow frequency peaks when several FFT bins map to one visible pixel. */
  maximum(values,start,end){let value=-Infinity;for(let index=Math.floor(start);index<Math.min(values.length,Math.max(Math.ceil(end),Math.floor(start)+1));index++)value=Math.max(value,values[index]);return value;}

  /** Connects the active media sources to listening gains and audio analysis nodes. */
  async initialize(tracks) {
    if (!this.context) this.context = new AudioContext();
    await this.context.resume();
    this.disconnect();
    this.analyser = this.context.createAnalyser(); this.analyser.fftSize = 8192; this.analyser.smoothingTimeConstant = .875;
    this.analyser.minDecibels=-120;this.analyser.maxDecibels=0;
    this.analyserL=this.context.createAnalyser();this.analyserR=this.context.createAnalyser();
    this.captureBus=this.context.createGain();this.captureBus.channelCount=2;this.captureBus.channelCountMode='explicit';
    for(const node of [this.analyserL,this.analyserR]){node.fftSize=8192;node.smoothingTimeConstant=.875;node.minDecibels=-120;node.maxDecibels=0;}
    // The analyser graph has a silent output; audible gains use a separate branch.
    const silent = this.context.createGain(); silent.gain.value = 0;for(const node of [this.analyser,this.analyserL,this.analyserR])node.connect(silent);silent.connect(this.context.destination); this.silent = silent;
    for (const track of tracks) {
      track.element.muted = false; track.element.volume = 1;
      const source = this.context.createMediaElementSource(track.element), audible = this.context.createGain();
      const stereo=this.context.createGain();stereo.channelCount=2;stereo.channelCountMode='explicit';source.connect(stereo);
      const split = this.context.createChannelSplitter(2);stereo.connect(split);
      const merger=this.context.createChannelMerger(2);merger.connect(audible);audible.connect(this.context.destination);audible.connect(this.captureBus);
      this.nodes.push({ kind: track.kind, source, stereo, audible, split, merger, filters:[],left: this.context.createGain(), right: this.context.createGain() });
    }
    this.wave = new Float32Array(this.analyser.fftSize); this.frequency = new Float32Array(this.analyser.frequencyBinCount);
    this.frequencyL=new Float32Array(this.analyser.frequencyBinCount);this.frequencyR=new Float32Array(this.analyser.frequencyBinCount);
    this.running = true; this.draw();
  }

  /** Captures the exact mixed and filtered listening signal for the manager-owned RTSP publisher. */
  async startCapture(send){
    if(!this.context||!this.captureBus)throw Error('Inicie o leitor de áudio antes de ativar a emissão.');
    await this.context.resume();
    if(!this.workletLoaded){await this.context.audioWorklet.addModule('/pcm-worklet.js');this.workletLoaded=true;}
    this.stopCapture();
    this.captureNode=new AudioWorkletNode(this.context,'recording-pcm',{numberOfInputs:1,numberOfOutputs:1,outputChannelCount:[2]});
    this.captureNode.port.onmessage=event=>send(event.data);
    this.captureSilent=this.context.createGain();this.captureSilent.gain.value=0;
    this.captureBus.connect(this.captureNode);this.captureNode.connect(this.captureSilent);this.captureSilent.connect(this.context.destination);
  }

  /** Releases the capture branch while leaving normal listening and graphs available. */
  stopCapture(){if(this.captureNode){this.captureBus?.disconnect(this.captureNode);this.captureNode.port.onmessage=null;this.captureNode.disconnect();this.captureSilent?.disconnect();this.captureNode=null;}}

  /** Applies the selected source, channel, listening gains, and graph filters. */
  configure(settings) {
    this.settings = settings;
    if (!this.context || !this.analyser) return;
    for (const n of this.nodes) {
      const selected = settings.source === 'mixed' || settings.source === (n.kind === 'audio' ? 'external' : 'camera');
      n.audible.gain.value = selected ? Math.pow(10, (n.kind === 'audio' ? settings.gain : settings.cameraGain) / 20) : 0;
      try { n.split.disconnect(); n.left.disconnect(); n.right.disconnect();for(const node of n.filters)node.disconnect(); } catch { }
      n.filters=[];
      for(let channel=0;channel<2;channel++){
        const filters=settings.filters||{},enabled=filters.Enabled&&(channel===0?filters.FilterL:filters.FilterR);
        const chain=[];
        const add=(type,frequency,q)=>{const node=this.context.createBiquadFilter();node.type=type;node.frequency.value=Math.min(frequency,this.context.sampleRate/2-1);node.Q.value=q;chain.push(node);n.filters.push(node);};
        if(enabled){if(filters.HighPass)add('highpass',filters.Cutoff,Math.SQRT1_2);if(filters.BandPass){add('highpass',filters.Low,Math.SQRT1_2);add('lowpass',filters.High,Math.SQRT1_2);}if(filters.Notch)for(let i=1;i<=filters.Harmonics;i++){const frequency=filters.RPM/60*i;if(frequency>=this.context.sampleRate/2)break;add('notch',frequency,Math.max(.01,frequency/filters.Width));}}
        const first=chain[0]||this.context.createGain();if(!chain.length)n.filters.push(first);
        n.split.connect(first,channel);for(let i=1;i<chain.length;i++)chain[i-1].connect(chain[i]);
        const last=chain.at(-1)||first;last.connect(n.merger,0,channel);
        if(selected){const gain=channel===0?n.left:n.right;last.connect(gain);last.connect(channel===0?this.analyserL:this.analyserR);}
      }
      // Visualize the selected channel independently of listening volume.
      if (selected) {
        n.left.gain.value = settings.channel === 'R' ? 0 : settings.channel === 'mix' ? .5 : 1;
        n.right.gain.value = settings.channel === 'L' ? 0 : settings.channel === 'mix' ? .5 : 1;
        n.left.connect(this.analyser); n.right.connect(this.analyser);
      }
    }
  }

  /** Draws the waveform, frequency bins, and scrolling spectrogram from the current audio samples. */
  draw() {
    if (!this.running) return;
    this.frame = requestAnimationFrame(() => this.draw());
    if (!this.analyser) return;
    if(this.isPlaying&&!this.isPlaying())return;
    const now=performance.now();if(now-(this.drawnAt||0)<40)return;this.drawnAt=now;
    this.analyser.getFloatTimeDomainData(this.wave); this.analyser.getFloatFrequencyData(this.frequency);
    this.analyserL.getFloatFrequencyData(this.frequencyL);this.analyserR.getFloatFrequencyData(this.frequencyR);
    const gain = this.settings?.plotGain || 1;
    const ratio=devicePixelRatio||1;
    const wave = this.canvases.wave, spectrum = this.canvases.spectrum, spec = this.canvases.spectrogram;
    let ctx = wave.getContext('2d'); ctx.fillStyle = '#102735'; ctx.fillRect(0, 0, wave.width, wave.height);
    ctx.strokeStyle = '#254856'; ctx.beginPath(); ctx.moveTo(0, wave.height / 2); ctx.lineTo(wave.width, wave.height / 2); ctx.stroke();
    ctx.strokeStyle = '#51d8c1'; ctx.lineWidth = 1.5*ratio; ctx.beginPath();
    let sum = 0;
    for (let i = 0; i < this.wave.length; i++) { sum += this.wave[i] ** 2; const x = i / this.wave.length * wave.width, y = wave.height / 2 - this.wave[i] * gain * wave.height / 2; i ? ctx.lineTo(x, y) : ctx.moveTo(x, y); } ctx.stroke();
    ctx = spectrum.getContext('2d'); ctx.fillStyle = '#102735'; ctx.fillRect(0, 0, spectrum.width, spectrum.height);
    let peak = -Infinity, peakIndex = 0;
    const bottom=spectrum.height-20*ratio,plotHeight=Math.max(1,bottom-18*ratio);
    for(const [values,color]of [[this.frequencyL,'#58a6ff'],[this.frequencyR,'#ffab58']]){ctx.strokeStyle=color;ctx.lineWidth=1.5*ratio;ctx.beginPath();for(let x=0;x<spectrum.width;x++){const value=this.maximum(values,x/spectrum.width*values.length,(x+1)/spectrum.width*values.length)+20*Math.log10(gain);const height=Math.max(0,Math.min(plotHeight,(value+120)/120*plotHeight));x?ctx.lineTo(x,bottom-height):ctx.moveTo(x,bottom-height);}ctx.stroke();}
    for(let i=2;i<this.frequency.length;i++)if(this.frequency[i]>peak){peak=this.frequency[i];peakIndex=i;}
    ctx.fillStyle = '#8daebc'; ctx.font = `${11*ratio}px Segoe UI`; ctx.fillText('0 Hz', 8*ratio, spectrum.height - 5*ratio);const limit=`${Math.round(this.context.sampleRate/2000)} kHz`;ctx.fillText(limit,spectrum.width-ctx.measureText(limit).width-8*ratio,spectrum.height-5*ratio);
    ctx.fillStyle='#58a6ff';ctx.fillText('L',10*ratio,14*ratio);ctx.fillStyle='#ffab58';ctx.fillText('R',30*ratio,14*ratio);
    // New samples enter at the top; history moves down, matching the v366 reading direction.
    ctx = spec.getContext('2d'); ctx.drawImage(spec, 0, ratio);
    for (let x = 0; x < spec.width; x++) { const value=this.maximum(this.frequency,x/spec.width*this.frequency.length,(x+1)/spec.width*this.frequency.length),v=Math.max(0,Math.min(1,(value+20*Math.log10(gain)+120)/120));ctx.fillStyle=`hsl(${210-v*170} ${50+v*40}% ${8+v*52}%)`;ctx.fillRect(x,0,1,ratio); }
    if (performance.now() - (this.reported || 0) > 250) {
      this.reported = performance.now(); const frequency = peakIndex * this.context.sampleRate / this.analyser.fftSize;
      this.report({ rms: Math.sqrt(sum / this.wave.length), frequency: peak > -90 ? frequency : 0, rpm: peak > -90 ? frequency * 60 / (this.settings?.flutes || 1) : 0 });
    }
  }

  /** Disconnects prior media and analysis nodes before another recording is loaded. */
  disconnect() { this.stopCapture();this.running = false; cancelAnimationFrame(this.frame); for (const n of this.nodes) { n.source.disconnect();n.stereo.disconnect();n.merger.disconnect();n.audible.disconnect();n.split.disconnect();n.left.disconnect();n.right.disconnect();for(const node of n.filters)node.disconnect(); } this.nodes = []; this.analyser?.disconnect();this.analyserL?.disconnect();this.analyserR?.disconnect();this.captureBus?.disconnect();this.silent?.disconnect(); }
}
