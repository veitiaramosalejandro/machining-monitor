// Module: ApiDocumentation.cs
// Embeds a development-only HTML and JavaScript console for sending requests and polling delivery receipts.

namespace MachiningMonitor.Service;

/// <summary>Provides a self-contained development API console without remote scripts or persistent key storage.</summary>
public static class ApiDocumentation
{
    public const string Html = """
        <!doctype html><html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width">
        <title>MachiningMonitor API</title>
        <style>body{font:16px system-ui;max-width:960px;margin:40px auto;padding:0 20px;color:#24313c}input,select,textarea,button{font:inherit;padding:10px;box-sizing:border-box}input,textarea{width:100%;margin:8px 0 20px}textarea{height:400px;font-family:monospace}button{cursor:pointer}pre{white-space:pre-wrap;background:#edf2f5;padding:16px}label{display:block}a{color:#176390}</style>
        <h1>MachiningMonitor API — contracts v6</h1>
        <p>Requests are acknowledged after durable local storage. A <b>queued</b> message has not yet been confirmed in SQL Server. This console is available in Development only.</p>
        <p><a href="/openapi/v1.json">OpenAPI specification</a></p>
        <label>API key<input id="key" type="password" autocomplete="off" placeholder="X-Api-Key (not saved)"></label>
        <label>MachineId (GUID)<input id="machine" placeholder="Use the configured machine GUID or the SolidSET machine-resource GUID"></label>
        <label>MachineName<input id="machineName" placeholder="Actual machine display name"></label>
        <label>Message<select id="kind"><option value="contexts">Context</option><option value="events">Event</option></select></label>
        <p><button id="sample">New example</button></p><label>Request JSON<textarea id="body" spellcheck="false"></textarea></label>
        <button id="send">Send request</button> <button id="status" disabled>Refresh delivery status</button><pre id="result">Ready.</pre>
        <script>

        // Resolves a console control by its DOM identifier.
        const el=id=>document.getElementById(id); const session=crypto.randomUUID(); let sequence=0,locationPath=null;

        // Creates a new context or event example with a fresh ID and a shared increasing source sequence.
        function sample(){const common={schemaVersion:6,machineId:el('machine').value.trim(),driverSessionId:session,sequence:++sequence,occurredAtUtc:new Date().toISOString(),executionId:'demo-cycle-1'};
        const data=el('kind').value==='contexts'?{...common,contextId:crypto.randomUUID(),machineName:el('machineName').value.trim()||null,programName:'DEMO.NC',part:'Demo part',partMaterial:'Steel',tool:'T01',toolType:'EndMill',toolMaterial:'CementedCarbide'}:{...common,eventId:crypto.randomUUID(),category:'Measurement',occurrence:'SPowerChanged',sPowerPercent:58,previousSPowerPercent:42};el('body').value=JSON.stringify(data,null,2);}

        // Sends an authenticated request, displays the response, and remembers the receipt URL for polling.
        async function call(path,options){try{const response=await fetch(path,{...options,headers:{'X-Api-Key':el('key').value,'Content-Type':'application/json'}});const text=await response.text();el('result').textContent=response.status+' '+response.statusText+'\n'+text;if(response.ok&&options.method==='POST'){locationPath=response.headers.get('Location');el('status').disabled=!locationPath;}}catch(error){el('result').textContent=error.message;}}

        // Refreshes the example when its type changes or the user requests a new identity.
        el('sample').onclick=sample;el('kind').onchange=sample;

        // Submits the editor contents to the selected ingestion endpoint.
        el('send').onclick=()=>call('/api/v6/'+el('kind').value,{method:'POST',body:el('body').value});

        // Polls the last accepted message without resubmitting its payload.
        el('status').onclick=()=>call(locationPath,{method:'GET'});sample();
        </script></html>
        """;
}
