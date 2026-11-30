import fs from 'node:fs';
import { pathToFileURL, fileURLToPath } from 'node:url';
import path from 'node:path';
import os from 'node:os';
import { randomUUID } from 'node:crypto';
// Run the real Nest receiver in isolation: no real socket, journal or application state is modified.
const [backendRoot,framesPath]=process.argv.slice(2);
if(!backendRoot||!framesPath)throw new Error('Supply the Nest backend root and captured playback frames JSON.');
const root=path.resolve(backendRoot,'dist/context')+'/';
const temp=fs.mkdtempSync(path.join(os.tmpdir(),'nest-playback-check-'));
const journal=pathToFileURL(path.join(temp,'journal.jsonl'));
process.env.CONTEXT_DEDUP_PATH=fileURLToPath(journal);
if(fs.existsSync(journal))fs.unlinkSync(journal);
const {ContextTcpClient}=await import(pathToFileURL(root+'context.tcp-client.js'));
const {ContextService}=await import(pathToFileURL(root+'context.service.js'));
const frames=JSON.parse(fs.readFileSync(framesPath,'utf8').replace(/^\uFEFF/,''));
const service=new ContextService();let contexts=0,events=0,acks=0;const types=new Set();
const originalSave=service.save.bind(service),originalEvent=service.recordEvent.bind(service);
service.save=(data)=>{contexts++;originalSave(data);};
service.recordEvent=(payload,occurrence)=>{
 events++;types.add(occurrence.value);originalEvent(payload,occurrence);
 if([7,16].includes(occurrence.value)&&service.getLatestEvent(payload.machineId)?.occurrence!==occurrence.value)throw new Error('Nest did not expose the tool event.');
};
const client=new ContextTcpClient(service,{});
let destroyed=false;
const socket={destroyed:false,write(data){const ack=JSON.parse(data.subarray(4).toString());if(ack.type!=='dataAck')throw new Error('Unexpected reply');acks++;},destroy(){destroyed=true;}};
client.socket=socket;client.currentConnectionId=1;
async function receive(payload){
 const body=Buffer.from(JSON.stringify({type:'data',requestId:randomUUID(),payload,version:1}));
 const head=Buffer.alloc(4);head.writeUInt32BE(body.length);
 const frame=Buffer.concat([head,body]);
 client.handleData(frame.subarray(0,3),socket,1);client.handleData(frame.subarray(3),socket,1);
 await client.frameProcessing;
 if(destroyed)throw new Error('Nest rejected the Service device frame.');
}
for(const frame of frames)await receive(frame);
for(const value of [1,2,3,7,11,16,17,18])if(!types.has(value))throw new Error('Missing event occurrence '+value);
const before=events;await receive(frames.find(f=>f.kind==='event'));
if(events!==before||acks!==frames.length+1)throw new Error('Duplicate handling or data acknowledgment failed.');
console.log('PASS: real PowerShell events -> HTTPS Service -> TLS device frames -> actual NestJS length framing/JSON/parser/DTO/store/ACK: '+contexts+' contexts, '+events+' events; tool events visible; duplicates suppressed.');
fs.unlinkSync(journal);
fs.rmdirSync(temp);
