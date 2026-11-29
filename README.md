# Machining Monitor v160

Send machineList on device-service authentication and changes to authorized machine membership, names or IDs. Program starts and connection probes do not resend it. See LEIA-ME_v160.txt.

# Machining Monitor v159

Send machine directories in standalone machineList data frames. ControlDeviceSimulator logs one receipt line without directory contents. See LEIA-ME_v159.txt.

# Machining Monitor v158

Require a current-service Driver start before treating historical production contexts as active. ControlDeviceSimulator explicitly logs received machine directories. See LEIA-ME_v158.txt.

# Machining Monitor v157

Initial device-service execution contexts include the current authorized machine directory. See LEIA-ME_v157.txt.

# Machining Monitor v155

Git excludes only Visual Studio cache and generated build outputs; source, tests and documentation remain included. See LEIA-ME_v155.txt.

# Machining Monitor v154

ControlDeviceSession and consistent control-device infrastructure names, with quality-specific operations retained. See LEIA-ME_v154.txt and docs/CONTROL_DEVICE.txt.

# Machining Monitor v153

ControlDeviceSimulator, independent control-device delivery settings and remaining tool life in PowerShell. See LEIA-ME_v153.txt.

# Machining Monitor v152

Reordered context sections and updated PowerShell context fields. See LEIA-ME_v152.txt.

# Machining Monitor v151

Standalone PowerShell event compatibility and separate work-order fields. See LEIA-ME_v151.txt and VALIDACAO_v151.txt.

# Machining Monitor v150

Recording and context/program lists display ProgramName independently of Work. See LEIA-ME_v150.txt.

# Machining Monitor v149

English XML summaries, explicit integration/lifecycle responsibilities and solution-wide documentation checks. See LEIA-ME_v149.txt and docs/CodeDocumentation.md.

# Machining Monitor v148

O serviço encaminha os eventos do Driver para o Dispositivo, com eventos e contextos identificados no log. Consulte LEIA-ME_v148.txt.

# Machining Monitor v147

Tratamento do cancelamento do ciclo de análise e validação do arranque com o Analyzer disponível mais tarde. Consulte LEIA-ME_v147.txt.

# Machining Monitor v146

CompleteDriverUsage com o log simplificado e diagnóstico explícito do áudio RTSP no Analyzer. Consulte LEIA-ME_v146.txt.

# Machining Monitor v145

CompleteDriverUsage com enumeráveis numéricos, designações em inglês e os ficheiros de parâmetros atualizados. Consulte LEIA-ME_v145.txt.

# Machining Monitor v105

Abas de configuração em `/settings`, áudio apenas RTSP e verificação TLS/protocolo do módulo de análise. Consulte `LEIA-ME_v105.txt`. O appsettings.json do Analyzer não é distribuído.

# Machining Monitor v99

Configuração em `/settings` com sete separadores. Consulte `LEIA-ME_v99.txt`. O appsettings.json do Analyzer não é distribuído.

# Machining Monitor

v98 separa a ativação dos modos na secção Análise IA e reúne as seleções de áudio junto das fontes RTSP. Consulte `LEIA-ME_v98.txt`. Compatível com Analyzer v97 e PowerShell v343.


v97 prepara as ligações antes da reprodução, mantém o servidor de áudio ativo e dá prioridade à paragem. Consulte `LEIA-ME_v97.txt`. Usar com PowerShell v343.


v96 permite arrancar o Analyzer sem parâmetros, usando appsettings.json. Consulte `LEIA-ME_v96.txt`. Compatível com PowerShell v342.


v95 permite usar o certificado do Windows no Analyzer pela impressão digital, incluindo chaves não exportáveis. Consulte `LEIA-ME_v95.txt`. Compatível com PowerShell v342.


v94 centraliza a análise no serviço, com PowerShell v342, tokens temporários e TLS. Consulte `LEIA-ME_v94.txt`.


v75 configures the Driver key directly in the `apiKey` constant at the start of
`examples/CompleteDriverUsage/Program.cs`, alongside host, machine, queue, and
port settings. No environment variable is required by this example.
See `LEIA-ME_v75.txt`.

v75 replaces `MachiningEvent` with the reduced schema version 7 atomic contract:
one occurrence, optional state, one JSON value, and optional notes. `MachineStateChanged`
is no longer an `EventOccurrence`; quality classification remains occurrence 10.

v75 introduces schema version 7 atomic machining events. Each event contains one
`EventOccurrence`, one JSON `Value`, optional `State`, and optional `Notes`.
Schema version 6 payloads remain accepted for transition from existing Drivers.

v70 keeps `CompleteDriverUsage` as the sole reusable-client integration example.
Its `Program.cs` starts with editable connection and queue settings; the Driver
key is read from `MACHININGMONITOR_API_KEY`. See `LEIA-ME_v70.txt`.

v69 adds `MachiningMonitor.Driver.Client`, the reusable persistent TCP/TLS client
now used by DriverSimulator. It provides high-level recording operations,
automatic reconnects, a SQLite outbox, typed failures, and unsolicited callbacks.
See `LEIA-ME_v69.txt`, `docs/DRIVER_CLIENT_INTEGRATION.md`, and
`examples/CompleteDriverUsage` for integration with a real Driver.

v68: simulator execution IDs use a GUID in N format without the `sim-` prefix,
in both desktop and console modes. See `LEIA-ME_v68.txt`.

v67: the simulator logs service-issued operation confirmations with their
transport and notification ID. Status polling updates only the status panel.
See `LEIA-ME_v67.txt`. HTTP/HTTPS and TCP/TLS remain supported.

v66: HTTP/HTTPS permanece disponivel e passa a existir TCP bidirecional com TLS,
com ligacao iniciada pelo Driver. O simulador aceita `tls://servidor:7443` para
enviar e receber por sockets. Ver `LEIA-ME_v66.txt` e `docs/TCP_TLS_PROTOCOL.txt`.

Aplicação de aquisição de eventos CNC e gravação automática de câmaras/áudio,
com página de configuração e DriverSimulator. Pode ser executada pela consola
do Visual Studio ou como serviço Windows.

O serviço inclui FFmpeg e FFprobe em `Tools/FFmpeg`, copiados automaticamente
para a compilação e publicação. Não é necessário manter `C:\Tools\FFmpeg\bin`.
Ver `docs/PUBLICATION.txt` e `docs/READING_CODE.txt` para publicar e acompanhar o código.

A página permite exportar/importar as definições da máquina entre PCs, sem copiar
ProgramData. Ver `docs/CONFIGURATION_TRANSFER.txt` para instalar com `-InitialSetup`,
obter o acesso inicial e importar sem transportar palavras-passe ou chaves.

Abrir `MachiningMonitor.slnx` e escolher `MachiningMonitor.Service` como projeto
de arranque. Para abrir também o simulador, usar **Depurar → Iniciar nova instância**
no projeto `DriverSimulator`, mantendo a consola do serviço em execução.

O `MachineId` é o GUID permanente da máquina e pode corresponder ao recurso
SolidSET; `MachineName` é o nome legível e editável. O Driver envia contexto,
início e fim e consulta o estado efetivo da gravação.

- [Configuração e operação](docs/OPERATIONS.md)
- [Comportamento das opções de gravação](docs/RECORDING.txt)
- [Contratos de contexto e evento](docs/CONTRACTS.md)
- [Exemplo completo de integração do Driver](examples/CompleteDriverUsage/README.md)
- [Reprodução das gravações](docs/PLAYBACK.txt)
- [Primeira utilização de SQL](docs/SQL_SETUP.md)
- [Instalação como serviço Windows](docs/WINDOWS_SERVICE.txt)
- [Identificadores já migrados](docs/MIGRATION.txt)
- [Limpeza de ProgramData e da solução](docs/MAINTENANCE.txt)
- [Validação](docs/VALIDATION.txt)

As configurações, chaves, filas e histórico são guardados fora da solução,
normalmente em `C:\ProgramData\MachiningMonitor`. Não substituir essa pasta ao
atualizar o código. Quem já converteu os identificadores para GUID não precisa
de repetir a migração nem alterar o esquema SQL para esta atualização.

O pacote contem apenas documentacao atual. Sobrepor um ZIP nao elimina ficheiros
antigos: consultar docs/MAINTENANCE.txt para os retirar manualmente.

A solucao inclui apenas Contracts, Service e DriverSimulator. Os projetos *.Checks
continuam nas respetivas pastas em tests/, mas nao sao carregados nem compilados
pela solucao. Podem ser adicionados de novo ou compilados pelo respetivo .csproj.
O projeto MachineIdMigration e o script de migracao local foram eliminados deste pacote. Para recuperar uma
instalacao antiga ainda por migrar, usar o pacote anterior arquivado.
Ver docs/TESTS.txt para utilizar os testes separadamente.
