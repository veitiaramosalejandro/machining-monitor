from pathlib import Path
import os,subprocess,tempfile,socket,time,urllib.request,urllib.error
root=Path(__file__).resolve().parents[2]
with tempfile.TemporaryDirectory(prefix='mm-v99-routes-') as work:
 with socket.socket() as s:
  s.bind(('127.0.0.1',0));port=s.getsockname()[1]
 env=dict(os.environ,MACHININGMONITOR_HOME=work,ASPNETCORE_ENVIRONMENT='Development',ASPNETCORE_URLS=f'http://127.0.0.1:{port}')
 with open(Path(work)/'host.log','w+',encoding='utf-8') as log:
  process=subprocess.Popen(['dotnet',str(root/'service/MachiningMonitor.Service/bin/Debug/net10.0/MachiningMonitor.Service.dll')],env=env,stdout=log,stderr=log)
  try:
   base=f'http://127.0.0.1:{port}'
   for _ in range(40):
    if process.poll() is not None:
     log.seek(0);raise RuntimeError(log.read())
    try:
     with urllib.request.urlopen(base+'/health/live',timeout=.2):break
    except (OSError,urllib.error.URLError):time.sleep(.2)
   else:
    log.seek(0);raise RuntimeError(log.read())
   with urllib.request.urlopen(base+'/settings') as response:
    html=response.read().decode('utf-8');assert response.status==200
    assert 'data-settings-tab' in html and 'Áudio externo gravado' in html
    assert response.headers['Cache-Control']=='no-store'
    assert "frame-ancestors 'none'" in response.headers['Content-Security-Policy']
   with urllib.request.urlopen(base+'/recording?legacy=1') as response:assert response.url==base+'/settings?legacy=1'
   try:urllib.request.urlopen(base+'/api/recording/machines')
   except urllib.error.HTTPError as e:assert e.code==401
   else:raise AssertionError('Unauthenticated API access')
   print('PASS: actual service /settings, legacy redirect with query, security headers and protected API')
  finally:
   process.terminate()
   try:process.wait(timeout=10)
   except subprocess.TimeoutExpired:process.kill();process.wait()
