# Machining Monitor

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
- [Integração mínima do Driver](examples/DriverIntegration/LEIA-ME.txt)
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
