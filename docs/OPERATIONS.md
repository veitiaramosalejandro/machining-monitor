# Configuração e operação do MachiningMonitor

A v10 acrescenta gravação por eventos e configuração web. Ver [RECORDING_V10.md](RECORDING_V10.md).

## Configuração

O projeto de arranque é `MachiningMonitor.Service`. O ficheiro appsettings.json
inclui valores de operação, mas não contém credenciais. O serviço recusa arrancar
sem pelo menos uma aplicação autorizada. Pode receber dados sem SQL configurado;
nesse caso, ficam em fila e a disponibilidade indica estado degradado.

Em desenvolvimento, usar Manage User Secrets no Visual Studio, no projeto do serviço:

```json
{
  "ConnectionStrings": {
    "MachiningMonitor": "Server=SERVIDOR\\INSTANCIA;Database=MachiningMonitor;Integrated Security=True;Encrypt=True;TrustServerCertificate=False;Connect Timeout=5"
  },
  "Security": {
    "Clients": [
      {
        "Name": "cnc-driver",
        "KeySha256": "SUBSTITUIR_PELO_HASH_SHA256_DE_64_CARACTERES",
        "MachineIds": ["CNC-01"],
        "QualitySources": ["LiveOperator"]
      }
    ]
  }
}
```

Substituir servidor, instância e máquina pelos valores reais. Usar o script
`scripts/New-ApiKey.ps1` para gerar uma chave aleatória e o hash. Guardar a chave
no Driver; configurar apenas o hash no serviço. Não partilhar a mesma chave entre
aplicações. A chave tem pelo menos 32 caracteres e é enviada no cabeçalho X-Api-Key.

Para a gestão, criar outra entrada com QualitySources = ["RecordingReview"]. Para
um componente automático, usar outra entrada com QualitySources = ["System"].
Uma lista vazia impede alterações de qualidade dessa aplicação. MachineIds não
aceita curingas e distingue maiúsculas de minúsculas.

Em publicação, configurar por variáveis de ambiente ou por appsettings.Local.json
ao lado do executável. Este ficheiro é ignorado no controlo de versões e não é
incluído na entrega. Exemplos de nomes de variáveis:

```text
ConnectionStrings__MachiningMonitor
Security__Clients__0__Name
Security__Clients__0__KeySha256
Security__Clients__0__MachineIds__0
Security__Clients__0__QualitySources__0
Ingestion__DataDirectory
ASPNETCORE_URLS
```

Em Linux, usar autenticação SQL ou uma configuração Kerberos adequada; autenticação
integrada Windows não fica automaticamente disponível. A conta de execução deve
ter acesso à base de dados e escrita na pasta local da fila. A base SQL deve ser
exclusiva do MachiningMonitor, mesmo usando uma instância partilhada.

## Base de dados

Partir de uma base MachiningMonitor existente e vazia. No SSMS, selecionar essa
base e executar apenas `database/001_CreateMachiningMonitor.sql`. O ficheiro cria
diretamente todas as tabelas, colunas, índices, vistas e histórico EF. A criação é
transacional e recusa uma base com tabelas. Não existe um segundo script a aplicar.

A configuração passo a passo está em [SQL_SETUP.md](SQL_SETUP.md). Em execução
normal, a conta precisa de SELECT/INSERT nas tabelas ma; as vistas completas
requerem permissão SELECT se forem usadas pela aplicação ou pelo utilizador.

| Objeto | Conteúdo |
| --- | --- |
| ma.Messages | Metadados comuns, hash e JSON completo original |
| ma.Contexts | Todos os campos específicos de contexto |
| ma.Events | Todos os campos específicos de evento |
| ma.ContextDetails / ma.EventDetails | Todos os campos dos contratos reunidos |
| dbo.__EFMigrationsHistory | Versão do esquema reconhecida pelo serviço |

A mensagem e as colunas específicas são gravadas na mesma transação. As migrações
EF são mantidas no projeto para futuras versões, mas não são necessárias para
completar a criação depois de executar o script único. O processamento local de execuções da v10 usa `recordings.db`, separado da
transferência SQL; consultar as regras de ordem e continuidade em RECORDING_V10.md.
## Execução no Visual Studio

1. Abrir MachiningMonitor.slnx no Visual Studio 2026 com o SDK .NET 10.
2. Definir MachiningMonitor.Service como projeto de arranque.
3. Configurar User Secrets e executar o script único na base vazia.
4. Executar o perfil MachiningMonitor. A página de configuração abre em /recording; /docs mantém a consola da API.

O perfil de desenvolvimento usa HTTPS em localhost:7243 e HTTP em localhost:5243.
Confiar no certificado de desenvolvimento quando solicitado pelas ferramentas .NET.
Em produção o serviço exige HTTPS para pedidos autenticados. Configurar certificado
de servidor no Kestrel ou usar um proxy de confiança com terminação HTTPS e ligação
HTTPS ao serviço. Não existem certificados ou palavras-passe incluídos no pacote.

## Respostas e falhas

- 202 + status queued: mensagem confirmada na fila local, ainda sem confirmação SQL.
- 200 + status stored: mensagem já confirmada no SQL Server.
- duplicate true: reenvio idêntico reconhecido; não foi criado outro registo.
- 400: contrato inválido, enumeração não definida ou campos incompatíveis.
- 401/403: credencial inválida ou origem/máquina não autorizada.
- 409: identificador ou sequência reutilizados com conteúdo diferente.
- 503: fila cheia, disco/SQLite indisponível; manter a mensagem no Driver e repetir.

Consultar GET /api/v6/messages/{id} para saber o estado da transferência. Um conflito
com dados já existentes no SQL deixa a mensagem blocked, preservada para diagnóstico.
Não é descartada e não entra num ciclo infinito de reenvio. O estado pode ser lido
no recibo; a correção exige diagnóstico dos identificadores, não edição manual do payload.

GET /health/live verifica se o processo responde. GET /health/ready exige chave e
verifica acesso à tabela SQL e contabiliza a fila das máquinas autorizadas; responde
503 quando o SQL está indisponível ou existem mensagens blocked. Isso não impede
a receção local enquanto existir capacidade. Os tempos de entrega são globais ao processo.

O Driver pode remover uma mensagem da sua fila quando recebe 200 ou 202, se a
política operacional aceitar a custódia pelo serviço. Se for exigida custódia SQL,
manter a cópia até obter status stored. A classificação do recibo não indica que
uma gravação começou ou que um evento já foi aplicado ao estado da máquina.

## Fila local e continuidade

DataDirectory é resolvido relativamente à pasta do executável; em produção, indicar
um caminho absoluto persistente, por exemplo C:\ProgramData\MachiningMonitor ou
/var/lib/machiningmonitor. Não usar uma partilha de rede nem pastas temporárias.
Só uma instância pode usar a mesma fila. SQLite usa WAL e synchronous FULL; a
resposta só é enviada depois de a transação local terminar.

O worker tenta transferir automaticamente em intervalos configuráveis, conservando
a ordem de receção local. A origem temporal dos eventos é mantida; a ordem de
chegada não é tratada como ordem causal. Uma falha de SQL não bloqueia o HTTP.
Se o processo terminar depois do commit SQL e antes de atualizar a fila, o reenvio
é reconhecido pela identidade e pelo hash. Não há uma transação distribuída.

MaximumPendingMessages limita queued + blocked (por omissão 100000). Os registos
stored são conservados para deduplicação e diagnóstico; esta versão não faz limpeza
automática nem define retenção de longo prazo. Monitorizar espaço em disco e incluir
a pasta da fila no plano de continuidade. Uma falha ou perda física desse disco
antes da entrega SQL pode perder dados já confirmados localmente. Para backups,
parar o serviço ou usar uma cópia consistente SQLite que inclua o WAL.

Em funcionamento, não eliminar a fila. Ao mudar de computador ou reinstalar, manter
o mesmo DataDirectory. Não executar múltiplas instâncias de produção para as mesmas
máquinas sem definir previamente as regras de coordenação e recuperação.

## Publicação e serviço Windows

```powershell
dotnet publish service/MachiningMonitor.Service -c Release -r win-x64 --self-contained false -o publish/windows
```

Configurar a pasta publicada, certificado, conta de serviço e fila antes de instalar.
Depois, numa consola administrativa, adaptar os caminhos e a conta de execução:

```powershell
sc.exe create MachiningMonitor binPath= '"C:\Services\MachiningMonitor\MachiningMonitor.Service.exe"' start= auto
sc.exe description MachiningMonitor "CNC context and event ingestion with durable SQL Server delivery"
sc.exe start MachiningMonitor
```

O exemplo cria o serviço com a conta padrão do Windows; definir a conta adequada à
autenticação SQL integrada e aos acessos necessários antes de o iniciar. A entrega
não instala serviços, não abre portas de firewall e não altera bases existentes.
Os logs são escritos na saída de consola; em produção, configurar a recolha dessa
saída ou um fornecedor de logs apropriado ao serviço Windows. Em systemd, são
recolhidos pelo journal. As métricas de fila e SQL estão disponíveis em /health/ready.

## Publicação Linux

```sh
dotnet publish service/MachiningMonitor.Service -c Release -r linux-x64 --self-contained false -o publish/linux
```

O ficheiro deployment/machiningmonitor.service é um exemplo systemd. Requer o
runtime ASP.NET Core 10, um utilizador de serviço, configuração da ligação SQL,
certificado HTTPS e pasta persistente. O exemplo usa Type=notify para a integração
Systemd. O núcleo não depende de PowerShell ou de APIs gráficas Windows.

## Limites desta etapa

Implementados: receção, validação estrutural e por ocorrência, autenticação,
persistência local, transferência SQL, deduplicação, consulta de recibos, migrações,
consola de desenvolvimento e simulador.

Ainda por implementar: processamento de execuções e contexto atual, validação
temporal contra execuções conhecidas, controlo FFmpeg/RTSP, multimédia, integração
da gestão MA, retenção automática e limites de aquisição por frequência/limiar.
As alterações de qualidade são armazenadas como eventos; não atualizam ainda
ficheiros de classificação da MA existente.


## Script único de criação

Consultar [SQL_SETUP.md](SQL_SETUP.md) e executar database/001_CreateMachiningMonitor.sql numa base vazia.
