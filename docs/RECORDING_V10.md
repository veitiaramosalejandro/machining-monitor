# Gravação automática — MachiningMonitor v10

## Objetivo e bases

Entrega completa construída a partir de `MachiningMonitor_Servico_v9_SQLServer.zip`
e da aplicação integral em `v319-validacao/MA`. Não depende de pacotes de diferenças.
As aplicações PowerShell não foram alteradas; continuam na v319.

O serviço recebe os eventos do Driver, controla diretamente o FFmpeg e escreve as
gravações. Não executa scripts PowerShell nem usa Windows Forms, MPV ou uma sessão
de utilizador aberta. Os auxiliares C# de leitura das durações e monitorização de
pacotes foram recuperados dos módulos completos da v319. Os argumentos de captura
foram adaptados para C# e são passados individualmente ao processo, sem uma shell.

## Começar

1. Abrir a solução completa `MachiningMonitor.slnx`. Manter a configuração SQL e
   as aplicações autorizadas da v9. Não voltar a executar o script de criação numa
   base já instalada. Esta versão não altera o esquema SQL da v9.
2. Configurar `Recording:FFmpegPath` com o caminho absoluto do FFmpeg instalado no
   servidor. A captura de vídeo requer suporte para `min_seg_duration` no muxer
   `segment`; os testes usaram FFmpeg 9.0.2. O FFmpeg não vem dentro deste pacote.
3. Garantir que a conta do serviço consegue executar esse programa, aceder às
   fontes RTSP e escrever na pasta dos dados e das gravações.
4. Criar uma chave própria de administração, separada da chave do Driver, com
   `CanConfigureRecording: true` e as máquinas que pode configurar. Esta permissão
   é `false` quando omitida. Utilizar `scripts/New-ApiKey.ps1` ou outro gestor de
   segredos para gerar a chave e configurar apenas o hash no serviço.
5. Executar o serviço e abrir `/recording` no seu endereço HTTPS, por exemplo
   `https://localhost:7243/recording` no perfil de desenvolvimento existente.
6. Entrar com a chave de administração, escolher a máquina, configurar as fontes,
   destino e modo, ativar a gravação automática e guardar.
7. O Driver envia um contexto completo e `ExecutionStarted` com um `ExecutionId`
   novo para cada ciclo; termina-o com `ExecutionCompleted` ou `ExecutionAborted`.

Exemplo dos novos elementos em User Secrets ou `appsettings.Local.json`, a juntar
às definições existentes. Os valores de chave abaixo são marcadores, não chaves válidas:

```json
{
  "Recording": {
    "FFmpegPath": "C:\\MachiningMonitor\\tools\\ffmpeg.exe",
    "StartupTimeoutSeconds": 30,
    "StopTimeoutSeconds": 15,
    "MaximumStartAgeSeconds": 60
  },
  "Security": {
    "Clients": [
      {
        "Name": "cnc-driver",
        "KeySha256": "HASH_SHA256_DA_CHAVE_DO_DRIVER",
        "MachineIds": ["CNC-01"],
        "QualitySources": ["LiveOperator"],
        "CanConfigureRecording": false
      },
      {
        "Name": "recording-administration",
        "KeySha256": "HASH_SHA256_DA_CHAVE_DE_ADMINISTRACAO",
        "MachineIds": ["CNC-01"],
        "QualitySources": ["RecordingReview"],
        "CanConfigureRecording": true
      }
    ]
  }
}
```

A página HTML não contém dados nem chaves. Todos os pedidos de dados e alterações
exigem `X-Api-Key`, o âmbito exato da máquina e, para configurações, a permissão de
administração. A chave introduzida na página fica apenas na memória desse separador.
HTTPS continua obrigatório fora de Development.

## Configuração no navegador

| Grupo | Definições efetivamente usadas na captura |
| --- | --- |
| Execução | Ativar/desativar por máquina, pasta no servidor, modo câmaras + áudio / áudio / câmaras |
| Câmaras | Nome, URL RTSP, utilizador, palavra-passe, seleção, ordem e desfasamento individual −5000…5000 ms |
| Áudio local Windows | Identificador, nome, deteção dos dispositivos acessíveis à conta do serviço e ganho −20…40 dB |
| Áudio RTSP | URL, utilizador, palavra-passe, ganho −20…40 dB e vários perfis guardados |
| Nível e buffer | Volume 0…1000%; buffer local 0…2000 ms, por defeito 50 ms |
| Blocos | Duração superior a zero e até 1440 minutos; valores fracionários permitidos |
| Vídeo | CRF 0…51 e presets ultrafast, superfast, veryfast, faster, fast e medium |
| Câmara indisponível | Falhar o arranque, ou autorizar explicitamente a captura apenas de áudio externo |

O destino é uma pasta do servidor, não do computador onde o navegador está aberto.
Cada máquina recebe uma subpasta com nome legível e um sufixo de identificação.
Cada gravação recebe data/hora e um identificador único. Para usar o gestor v319,
selecionar a subpasta da máquina como localização das gravações.

As alterações aplicam-se à próxima execução. A gravação em curso mantém uma
fotografia das definições e a revisão com que arrancou. Uma revisão desatualizada
é recusada com HTTP 409 para evitar sobrescrever alterações feitas noutra página.

Pode importar `config.json` da v319. URLs com credenciais incorporadas são
separados nos campos próprios durante a importação. Palavras-passe DPAPI da conta
Windows interativa não são convertidas: reintroduzi-las na página sob a conta do
serviço. Campos adicionais são conservados em `Preferences` e editáveis no grupo
de compatibilidade, sem serem descartados na importação/exportação.

Preferências de gráficos, canal de espectro, ganho de visualização, audição e idioma
das aplicações antigas são conservadas para a migração; não ligam visualização,
audição ou tradução da página nesta versão. A página v10 é em português.

## Relação com o Driver

Os endpoints e contratos v6 da v9 mantêm-se. Não há um novo comando proprietário
para começar ou parar:

| Mensagem | Efeito |
| --- | --- |
| Contexto completo | Conserva os dados da máquina/programa/ferramenta; quando aplicável, integra a timeline da gravação |
| ExecutionStarted | Abre uma gravação se a máquina estiver ativada, não houver outra nessa máquina e o início estiver dentro do prazo |
| ExecutionCompleted | Envia `q` ao FFmpeg da mesma máquina/execução, aguarda saída e finaliza os ficheiros |
| ExecutionAborted | Faz a mesma finalização segura e conserva o estado `aborted` |
| Pausa, estado, alarme ou troca de ferramenta | Conserva a ocorrência; não inicia nem termina a execução por inferência |

`ExecutionId` identifica um ciclo e não deve ser reutilizado. Um novo arranque do
Driver usa outro `DriverSessionId`, preservando o `ExecutionId` se estiver a
comunicar o fim do mesmo ciclo. Um evento sem `ExecutionId` só é associado à
gravação ativa da mesma máquina/sessão; não se inventa uma identidade de execução.

O serviço não controla a CNC. Um HTTP 202 continua a significar custódia local
durável da mensagem e não confirma que já existe multimédia. A página e
`GET /api/recording/executions` mostram o estado real da gravação.

## Continuidade e tempos

- A captura lê a fila local independentemente da transferência SQL. Uma falha de
  SQL não impede iniciar/finalizar gravações enquanto houver capacidade local.
- Um cursor persistente, separado dos recibos SQL, permite retomar o processamento.
  As execuções são identificadas por máquina e `ExecutionId`; reenvios não abrem
  outra gravação, mesmo com um novo `EventId` para o mesmo ciclo.
- Máquinas distintas podem gravar simultaneamente. Duas execuções sobrepostas na
  mesma máquina produzem `conflict`, preservando a gravação que já estava ativa.
- Um fim recebido antes do início produz `ended_without_start`. O início que
  chegar depois não grava dados de uma execução que já acabou.
- Inícios antigos são `missed`; o limite é 60 s por defeito. Inícios mais de 5 s no
  futuro também não iniciam captura. Sincronizar os relógios do Driver e do serviço.
- A espera por dados de todas as saídas tem prazo fixo. RTSP sem áudio durante a
  captura, falha do FFmpeg ou do diagnóstico produzem erro e preservam os blocos.
- Numa paragem normal do serviço tenta-se finalizar o FFmpeg. Após uma interrupção
  abrupta, a execução fica `interrupted`, conserva-se o material existente e não se
  reinicia a gravação como se não houvesse uma lacuna. O último MP4 pode não ter
  cabeçalho finalizado; o diagnóstico assinala blocos ilegíveis.
- Não existe recuperação retroativa de multimédia nem pré-gravação nesta versão.
  `DriverStartedAtUtc` é o instante declarado na máquina; `CaptureStartedAtUtc` é
  a observação de dados de saída pelo serviço. Ambos são conservados, sem esconder
  a latência de rede, arranque ou sondagem de câmaras.

## Ficheiros e compatibilidade

São produzidos os nomes esperados pela v319: `video_%06d.mp4`,
`camera_02_%06d.mp4` e seguintes, `audio_%06d.wav`, listas CSV de segmentos,
`metadata.json`, `contexts.json`, `events.json`, `ffmpeg.log` e
`segment_diagnostics.json`. Vídeo H.264 com keyframes forçados e proteção de duração
mínima; áudio de câmara AAC opcional; áudio externo PCM s16le sem compressão.
Os desfasamentos e o relógio comum seguem a política da v319.

O contexto não é duplicado em `metadata.json`. A timeline usa o formato v319 com
`schema_version: 1` e `time_reference: playback_seconds`. Os eventos incluem as
máscaras de alteração de qualidade, estado e parâmetros S/F para a herança da v319.
As medições originais do Driver permanecem também no SQL e nos dados originais.

`driver_messages.json` conserva os payloads e os tempos originais/receção. Eventos
fora do intervalo de multimédia não recebem tempos artificiais na timeline.
`recording_configuration.json` conserva a fotografia das definições, sem segredos.
Durante a captura, as mensagens são persistidas em SQLite; os ficheiros de eventos
são exportados na finalização, sem reescrever toda a timeline a cada medição.

## Dados locais e credenciais

Em `Ingestion:DataDirectory` existem a fila da v9, `recordings.db`,
`recording-config/` e `keys/`. As credenciais RTSP são protegidas com ASP.NET Data
Protection; em Windows, as chaves são protegidas com DPAPI da conta do serviço.
Restringir permissões e guardar estes dados de forma persistente. Mudar de conta
ou perder as chaves exige reintroduzir as credenciais. Em Linux, proteger os
ficheiros de chaves com permissões adequadas e proteção do volume.

A API devolve apenas a indicação de que existe uma palavra-passe. `null` mantém
a credencial para o mesmo endpoint; uma string vazia remove-a. Uma mudança de
endpoint não herda segredos de outra fonte. O log de captura mascara o utilizador
e a palavra-passe dos URLs RTSP.

## Migração gradual

Esta fase substitui o controlo da gravação e as suas definições de captura.
Visualização ao vivo, gráficos, reprodução, edição, extrações, gestão de ficheiros
e agendamentos manuais das aplicações PowerShell ainda não foram transferidos
para o navegador. Os agendamentos e temporizadores não concorrem com os eventos
do Driver: nesta fase, é o Driver que determina o início e o fim do ciclo.
As aplicações v319 continuam utilizáveis com os ficheiros criados pelo serviço.

## API de gestão

| Método | Caminho | Acesso |
| --- | --- | --- |
| GET | `/recording` | Estrutura da página; sem dados embutidos |
| GET | `/api/recording/machines` | Máquinas da chave e permissão de configuração |
| GET | `/api/recording/executions` | Até 200 execuções recentes das máquinas da chave |
| GET / PUT | `/api/recording/configuration/{machine}` | Administração dessa máquina |
| GET | `/api/recording/audio-devices/{machine}` | Administração; dispositivos Windows do servidor |

Não há botão de paragem manual nesta fase. Parar uma gravação pelo Driver usa os
eventos de fim do contrato; parar o serviço é registado como interrupção.

## Validação no destino

Antes da utilização em produção, testar com o Driver e a CNC reais, câmaras,
AudioRTSP, conta Windows do serviço e destino de armazenamento. Foram realizados
ensaios locais reais com FFmpeg e RTSP, não uma validação da máquina industrial.

Para ensaiar com o simulador, fornecer a chave no ambiente e executar
`dotnet run --project simulator/DriverSimulator -- https://localhost:7243 CNC-01 20`.
O último argumento é a espera em segundos antes do fim (1…3600; por defeito 20).
Numa máquina ativada, este ensaio pode criar uma gravação real.
