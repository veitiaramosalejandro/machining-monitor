import assert from 'node:assert/strict';
import fs from 'node:fs';
import vm from 'node:vm';
let Processor;
class WorkletStub{constructor(){this.messages=[];this.port={postMessage:buffer=>this.messages.push(buffer)};}}
vm.runInNewContext(fs.readFileSync(new URL('../../recording-manager/MachiningMonitor.RecordingManager/wwwroot/pcm-worklet.js',import.meta.url),'utf8'),{AudioWorkletProcessor:WorkletStub,registerProcessor:(_,value)=>Processor=value});
const node=new Processor(),left=Float32Array.from({length:128},(_,index)=>index%2?.5:-2),right=Float32Array.from({length:128},(_,index)=>index%2?-.25:1.5);
for(let index=0;index<32;index++)assert.equal(node.process([[left,right]],[[new Float32Array(128),new Float32Array(128)]]),true);
assert.equal(node.messages.length,1);assert.equal(node.messages[0].byteLength,16384);
const first=new DataView(node.messages[0]);assert.equal(first.getInt16(0,true),-32767);assert.equal(first.getInt16(2,true),32767);assert.equal(first.getInt16(4,true),16384);assert.equal(first.getInt16(6,true),-8192);
for(let index=0;index<32;index++)node.process([],[[new Float32Array(128),new Float32Array(128)]]);
assert.equal(new Uint8Array(node.messages[1]).some(value=>value!==0),false);
for(let index=0;index<32;index++)node.process([[new Float32Array(128).fill(-.25)]],[[new Float32Array(128),new Float32Array(128)]]);
const mono=new DataView(node.messages[2]);assert.equal(mono.getInt16(0,true),-8192);assert.equal(mono.getInt16(2,true),-8192);
console.log('PASS: PCM estéreo em blocos limitados, saturação, ordem dos bytes, silêncio em pausa e duplicação mono.');
