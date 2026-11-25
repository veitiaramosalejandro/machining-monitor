/** Converts the browser's processed stereo output to bounded little-endian PCM blocks. */
class RecordingPcmProcessor extends AudioWorkletProcessor {

  /** Allocates one small reusable output block without opening files or network connections. */
  constructor(){super();this.buffer=new ArrayBuffer(16384);this.view=new DataView(this.buffer);this.offset=0;}

  /** Copies actual playback samples, including silence during pause, without blocking the audio thread. */
  process(inputs,outputs){
    const channels=inputs[0]||[],frames=outputs[0]?.[0]?.length||128;
    for(let frame=0;frame<frames;frame++){
      const left=channels[0]?.[frame]||0,right=channels[1]?.[frame]??left;
      this.view.setInt16(this.offset,Math.round(Math.max(-1,Math.min(1,left))*32767),true);
      this.view.setInt16(this.offset+2,Math.round(Math.max(-1,Math.min(1,right))*32767),true);this.offset+=4;
      if(this.offset===this.buffer.byteLength){this.port.postMessage(this.buffer,[this.buffer]);this.buffer=new ArrayBuffer(16384);this.view=new DataView(this.buffer);this.offset=0;}
    }
    return true;
  }
}
registerProcessor('recording-pcm',RecordingPcmProcessor);
