# Comparação do contexto com a MA v315

A primeira definição C# foi baseada num Gravar.ps1 antigo e nos ficheiros
incrementais da v315, sem verificar o contexto completo. Isso deixou campos em
falta. Esta revisão corrige a comparação, sem alterar ficheiros da MA.

## Fontes verificadas

A v315 é uma atualização incremental sobre a v314 e contém apenas dois módulos
de configuração/segmentação de gravação. O contexto da versão efetiva é herdado
das atualizações anteriores. A pesquisa dos ZIPs MA_vN até à v315 e das pastas
extraídas identificou as últimas versões disponíveis destes módulos:

| Módulo | Atualização | Evidência consultada |
| --- | --- | --- |
| Recording_Contexts.ps1 | v278 | New-EmptyRecordingContext e Test-RecordingContexts |
| Recording_Metadata.ps1 | v274 | Campos do editor de contexto e parâmetros |
| Recording_Split.ps1 | v277 | Modelo de extração e conversão do tempo de uso |
| Gravar_Sessoes.ps1 | v310 | Modelos tipados de gravação, incluindo Strategy e tempo de uso |
| Recording_AudioSettings.ps1 / Recording_Segments.ps1 | v315 | Conteúdo da atualização e LEIA-ME_v315.txt |

O inventário contém os 27 campos terminais da função New-EmptyRecordingContext,
extraídos por análise sintática sem executar os scripts de referência. Os hashes
dos ficheiros consultados e o mapa verificável estão na fixture de testes
`tests/MachiningMonitor.Checks/Fixtures/ma315-context-field-map.json`.

## Correspondência de campos

| Campo no contexto MA | Campo(s) em MachiningContext |
| --- | --- |
| Machine | MachineName |
| Operator | Operator |
| Work | Work |
| Part | Part |
| PartMaterial | PartMaterial, PartMaterialDesignation |
| Operation | Operation |
| Strategy | Strategy |
| Tool.Tool | Tool |
| Tool.Type | ToolType, ToolTypeDesignation |
| Tool.Material | ToolMaterial, ToolMaterialDesignation |
| Tool.HeightMm | ToolHeightMm |
| Tool.DiameterMm | ToolDiameterMm |
| Tool.CornerRadiusMm | ToolCornerRadiusMm |
| Tool.Flutes | ToolTeethCount |
| Tool.RemainingUsePercent | ToolRemainingUsePercent |
| Tool.UsageTimeAtProgramStartMinutes | ToolUsageTimeAtProgramStartMinutes |
| Parameters.StkXY | StockXYMm |
| Parameters.StkZ | StockZMm |
| Parameters.IncXY | IncrementXYMm |
| Parameters.IncZ | IncrementZMm |
| Parameters.SpindleSpeed.ProgrammedRpm | ProgrammedSpindleRpm |
| Parameters.SpindleSpeed.AdjustmentPercent | SpindleOverridePercent |
| Parameters.SpindleSpeed.AdjustedRpm | AdjustedSpindleRpm |
| Parameters.FeedRate.ProgrammedMmPerMin | ProgrammedFeedMmPerMin |
| Parameters.FeedRate.AdjustmentPercent | FeedOverridePercent |
| Parameters.FeedRate.AdjustedMmPerMin | AdjustedFeedMmPerMin |
| Notes | Notes |
## Significado e validação

- Strategy é uma descrição textual da estratégia de maquinagem.
- ToolUsageTimeAtProgramStartMinutes preserva o tempo acumulado no início do
  programa, em minutos. Exemplo: 02:05:30 corresponde a 125,5 minutos. Não é o
  tempo decorrido desde o início da gravação nem uma percentagem de vida.
- StockXYMm, StockZMm, IncrementXYMm e IncrementZMm são opcionais, em mm, e
  aceitam zero. Valores negativos ou não finitos são rejeitados.
- ToolCornerRadiusMm é o raio de canto em mm, não negativo.
- ToolRemainingUsePercent representa a vida/uso restante, entre 0 e 100%.
- ToolTeethCount corresponde a Tool.Flutes e é um inteiro positivo.
- Contextos antigos podem omitir os novos campos; ficam null, sem inventar valores.

Os campos programados, ajustados e de ferramenta respeitam a validação não
negativa do modelo MA. As medições reais e S/W Power mantêm a semântica dos sinais
nativos, distinta das grandezas programadas. As designações livres preservam
os textos de material/tipo quando os enumeráveis representam apenas famílias.

## Persistência e limites da verificação

O contrato continua com SchemaVersion 6: os novos campos são opcionais. O serviço valida-os e preserva-os no JSON integral e nas colunas de ma.Contexts, no esquema criado pelo script único 001_CreateMachiningMonitor.sql. Os metadados comuns estão em ma.Messages e a vista ma.ContextDetails reúne o contrato completo. Os exemplos, o simulador e os testes foram atualizados.

A comparação verifica os campos do modelo de contexto herdado pela v315; não
significa que toda a aplicação PowerShell tenha sido reconstruída ou testada.
O exportador para contexts.json e a gravação RTSP continuam por implementar.
