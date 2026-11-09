# Validação da v10 — 4 de novembro de 2026

Base: pacote completo do serviço v9 e aplicação completa v319. Nenhuma alteração
nos ficheiros de referência nem nas aplicações PowerShell.

## Resultados

- Solução completa .NET 10: compilação sem erros nem avisos.
- Verificações existentes: **727 passaram com SQL Server real**, numa base
  temporária isolada, removida pelos próprios testes. A autenticação Windows foi
  executada com acesso normal à instância local de desenvolvimento; a execução
  restrita não conseguia estabelecer TLS/SSPI. Não foi alterada a configuração SQL.
- Gravação/configuração: **61 verificações passaram**, incluindo captura real com
  FFmpeg 9.0.2 e servidor RTSP MediaMTX local. A integração de gravação usa SQL
  deliberadamente indisponível para verificar a independência entre captura e entrega.
- Leitores v319: contextos e eventos dos ficheiros gerados foram lidos e validados
  pelas funções originais da aplicação completa, incluindo herança de parâmetros.
- Navegador: acesso com chave de ensaio, alteração de modo, fonte e duração dos
  blocos, gravação da revisão e confirmação após recarregar. Sintaxe JavaScript
  verificada com Node.

## Casos de gravação exercitados

Três modos; duas câmaras (uma sem áudio próprio); áudio externo RTSP; ficheiros
segmentados reais; offsets positivos e negativos; codecs e ganhos; configuração
durante captura sem alterar a fotografia ativa; duas máquinas em simultâneo;
uma máquina terminar sem afetar a outra; receção de contextos, ajuste de rotação
e classificação de qualidade; artefactos compatíveis com a v319; reenvio idêntico;
novo evento de início para a mesma execução; conflito de execuções; fim antes de
início; início antigo; aborto; câmara indisponível com fallback explicitamente
autorizado; interrupção abrupta do serviço e recuperação sem duplicar captura.

Também foram verificados: segredos ocultos na API, proteção no armazenamento,
preservação da palavra-passe apenas para a mesma origem, revisão concorrente,
permissões distintas de Driver/administração, isolamento por máquina, validação
de valores não finitos, blocos nulos, URL inválido, credenciais embutidas,
campos nulos e limites de desfasamento.

## Repetir

Na raiz da solução:

```powershell
dotnet restore
dotnet build -m:1
$env:MACHININGMONITOR_TEST_FFMPEG = 'C:\Ferramentas\ffmpeg.exe'
$env:MACHININGMONITOR_TEST_MEDIAMTX = 'C:\Ferramentas\mediamtx.exe'
dotnet run --project tests/MachiningMonitor.Checks --no-build
```

Sem as duas ferramentas, só a integração real RTSP é assinalada como SKIPPED;
as verificações de configuração e argumentos continuam a correr. Sem SQL, passam
217 verificações existentes; com `MACHININGMONITOR_TEST_SQL` configurado numa
instância de desenvolvimento que permita criar/remover bases temporárias,
corre o conjunto SQL completo. Consultar VALIDATION.md para as regras de isolamento.

Os artefactos de integração permanecem numa pasta temporária, cujo caminho é
apresentado pelo teste. A verificação de compatibilidade pode ser repetida com:

```powershell
pwsh -NoProfile -File scripts/Validate-V319Artifacts.ps1 `
  -Ma319Directory 'C:\Referencias\v319\MA' `
  -RecordingsDirectory 'C:\PastaTemporariaDoTeste\recording-checks\recordings'
```

Este script lê as definições das funções da v319 sem abrir a aplicação ou alterar
as referências. Não é usado pelo serviço em execução.

## Limites de validação

Não foi realizada uma instalação de produção como serviço Windows, nem ensaio
com o Driver/CNC/câmaras físicos. O áudio local DirectShow e as permissões dos
dispositivos devem ser ensaiados com a conta real do serviço. Linux não foi
ensaiado. Os testes não demonstram sincronização acústica de fontes físicas nem
funcionamento contínuo durante vários dias.
