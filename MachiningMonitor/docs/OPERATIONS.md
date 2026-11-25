# Configuração e operação

O projeto de arranque é `MachiningMonitor.Service`. Após a primeira execução,
as definições da máquina de instalação ficam em
`C:\ProgramData\MachiningMonitor\appsettings.Local.json`, ou na pasta indicada
por `MACHININGMONITOR_HOME`. Variáveis de ambiente podem sobrepor estes valores.

A configuração persistente tem prioridade sobre os User Secrets e ficheiros
locais da solução depois da primeira inicialização. Não duplicar clientes
antigos em variáveis de ambiente. A aplicação pode gravar e aceitar eventos sem
SQL disponível; nesse caso, a entrega SQL fica em fila local e o estado de
disponibilidade pode indicar degradação.

Para a primeira inicialização, configurar um cliente administrativo com
`CanConfigureRecording=true`, hash SHA-256 de uma chave forte e `MachineIds=[]`.
`scripts/New-ApiKey.ps1` permite gerar uma chave e o respetivo hash. Guardar a
chave, não a publicar no código nem no Git. As definições de ligação SQL e os
clientes iniciais podem ser configurados nos User Secrets do projeto antes
da primeira criação da pasta persistente.

Na página `/recording`, entrar com a chave administrativa, definir credenciais
de acesso e criar a máquina. O GUID proposto pode ser substituído pelo GUID do
recurso SolidSET antes de criar; depois da criação apenas o nome é editável.
Cada máquina dispõe de uma chave exclusiva do Driver. Consultar a chave
existente em **Chave do Driver**; gerar uma nova apenas para uma rotação deliberada.

Configurar fontes, pasta de gravações e modo, ativar a máquina e guardar.
Consultar [as regras das opções de falha](RECORDING.txt). A conta Windows da
aplicação precisa de acesso a FFmpeg, fontes, pastas e certificados HTTPS.
Manter a mesma conta e `data\keys` ao atualizar para preservar segredos protegidos.

No DriverSimulator, preencher endereço efetivo do serviço, MachineId GUID,
MachineName, chave do Driver e programa. **Iniciar gravação** envia contexto e
início; aguardar **A gravar**. **Parar gravação** envia o fim; aguardar
**Gravação concluída**, verificando também os avisos e os ficheiros produzidos.

Os logs do serviço ficam em `logs` dentro da pasta persistente, com rotação e
retenção limitadas. O log da captura pode ser consultado na página. Para limpar
ficheiros antigos consultar [manutenção](MAINTENANCE.txt); nunca apagar bases
SQLite, ficheiros WAL ou chaves para resolver um aviso.

A integração do Driver deve conservar identidades e mensagens numa fila
persistente. Um timeout não prova que o pedido foi rejeitado nem para a captura.
O exemplo em `examples/CompleteDriverUsage` usa a fila SQLite persistente de
`MachiningMonitor.Driver.Client` e recebe confirmacoes por callbacks.
