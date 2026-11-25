> Contrato atual (v132): `MachiningContext` e `MachiningEvent` usam valores numéricos nos campos enumeráveis. Usar `MachiningContractJson.Options` para serializar todos os campos, incluindo `null`. As secções e exemplos históricos abaixo que descrevem eventos anteriores ao contrato atómico não substituem as classes atuais.

# MachiningMonitor — contratos de transporte

Biblioteca C# para partilhar entre o Driver e o serviço. Abrir
`MachiningMonitor.slnx` no Visual Studio 2026. O serviço implementa estes contratos e
endpoints. Os eventos de execucao controlam a gravacao de multimedia; ver RECORDING.txt.

MachiningEvent usa SchemaVersion 7. Cada evento e atomico: uma Occurrence, um Value,
State opcional e Notes opcional. QualityClassificationChanged conserva o identificador 10.
MachineStateChanged nao pertence a EventOccurrence; o estado e enviado em State.
As rotas de ingestao sao `/api/v6`.

## Endpoints de receção

| Método | Rota | Corpo |
| --- | --- | --- |
| POST | `/api/v6/contexts` | Um `MachiningContext` |
| POST | `/api/v6/events` | Um `MachiningEvent` |

HTTPS, `Content-Type: application/json`, nomes JSON em camelCase. Autenticação
por credencial própria de cada Driver, associada às máquinas autorizadas;
segredos fora do código e do corpo das mensagens.

Resposta após persistência local durável (HTTP 202):

```json
{"messageId":"e1320313-d4ea-437c-bce0-4f367320a765","status":"queued"}
```

`messageId` corresponde a ContextId ou EventId. HTTP 200 apenas após confirmação no SQL Server; HTTP 202 para mensagem guardada localmente
; um reenvio idêntico usa o mesmo estado e inclui `duplicate: true`. Não significa que a gravação já
começou ou que o evento já foi processado.

Erros: 400 para contrato inválido; 401/403 para autenticação/autorização;
409 para reutilização de identificador ou sequência com conteúdo diferente;
503 para indisponibilidade de persistência. Erros no formato Problem Details.

## Regras comuns

- MachiningEvent deve usar SchemaVersion 7; IDs GUID não vazios; MachineId como GUID permanente não vazio (pode ser o GUID do recurso máquina no SolidSET);
  Sequence positiva e crescente, partilhada pelos dois tipos de mensagem,
  por máquina/sessão. DriverSessionId novo em cada arranque do Driver.
- OccurredAtUtc é o instante de origem, com offset UTC zero. O serviço guarda
  separadamente a hora de receção. Nunca substituir o tempo de origem.
- IDs e conteúdo são gerados uma vez no Driver e preservados nos reenvios.
  O serviço deduplica por ID e verifica também máquina/sessão/sequência.
- O Driver conserva mensagens numa fila durável até receber confirmação.
  Falhas de rede, 429 e 5xx permitem repetição com espera progressiva.
  400/409 exigem diagnóstico; não repetir indefinidamente sem correção.
- Sequências em falta são detetadas; mensagens atrasadas são conservadas sem
  fazer regredir o contexto atual. A política de reordenação e reconciliação
  será implementada no processador de execuções.
- ExecutionId, se fornecido, identifica um ciclo, é estável e não é o nome do
  programa. É opcional enquanto o Driver não conhecer o ciclo.
- Valores numéricos devem ser finitos. null significa desconhecido; zero
  representa um valor conhecido igual a zero. Limites físicos dependem da CNC.

## Contexto

Enviar uma fotografia completa ao ligar/religar e quando algum campo mudar.
OccurredAtUtc indica quando passa a vigorar. Não é uma atualização parcial:
null não herda o valor anterior. Uma troca de ferramenta origina um novo
ContextId e preserva o histórico. A reconexão não altera retroativamente o
contexto de intervalos sem observação.

O objeto Value contém apenas os dados da ocorrência atual. 100 significa 100% quando
uma ocorrência de ajuste usa uma percentagem.
AdjustedSpindleRpm e AdjustedFeedMmPerMin representam os valores comandados após
o ajuste, em rpm e mm/min. Podem ser enviados em vez das percentagens, ou em
conjunto. ActualSpindleRpm e ActualFeedMmPerMin são os valores reais medidos.
SPowerPercent e WPowerPercent são os sinais de carga/potência em percentagem.
No contexto, as medições correspondem ao instante da fotografia. A sua variação
é enviada em eventos Measurement; não é necessário criar um contexto por amostra.
Campos desconhecidos ficam null; não estimar um valor que a CNC não disponibiliza.

## Tipos de evento propostos

Os campos livres Type, Value, PreviousValue e Unit foram substituídos por
enumerações e campos com grandeza e unidade explícitas.

| Category | Occurrence | Campos específicos |
| --- | --- | --- |
| `Execution` | `ExecutionStarted` | ExecutionId obrigatório |
| `Execution` | `ExecutionCompleted` | ExecutionId obrigatório |
| `Execution` | `ExecutionAborted` | ExecutionId obrigatório; Code/Message opcionais |
| `MachineState` | `MachineStateChanged` | State obrigatório; PreviousState opcional |
| `Adjustment` | `SpindleAdjusted` | SpindleOverridePercent ou AdjustedSpindleRpm (pelo menos um) |
| `Adjustment` | `FeedAdjusted` | FeedOverridePercent ou AdjustedFeedMmPerMin (pelo menos um) |
| `Tool` | `ToolChange` | Início da troca de ferramenta; ContextId obrigatório, referindo o novo contexto. A ocorrência seguinte normalmente marca o fim do intervalo. |
| `Alarm` | `AlarmRaised` | Code obrigatório; Message opcional |
| `Alarm` | `AlarmCleared` | Code obrigatório; Message opcional |
| `Quality` | `QualityClassificationChanged` | ExecutionId, Classification, ClassificationSource e ClassifiedAtUtc obrigatórios; PreviousClassification opcional |
| `Measurement` | `ActualSpindleSpeedChanged` | ActualSpindleRpm obrigatório; PreviousActualSpindleRpm opcional |
| `Measurement` | `ActualFeedRateChanged` | ActualFeedMmPerMin obrigatório; PreviousActualFeedMmPerMin opcional |
| `Measurement` | `SPowerChanged` | SPowerPercent obrigatório; PreviousSPowerPercent opcional |
| `Measurement` | `WPowerChanged` | WPowerPercent obrigatório; PreviousWPowerPercent opcional |

Category é a categoria funcional; Classification é exclusivamente a classificação
de qualidade. Category e Occurrence devem ser coerentes
com a tabela. Unknown não é aceite para estes dois campos. As enumerações têm
valores numéricos explícitos para estabilidade, mas em JSON usam os nomes textuais
acima. Validar Enum.IsDefined no endpoint, incluindo State/PreviousState quando
presentes: o conversor JSON padrão também permite números.

Cada ajuste é uma ocorrência, incluindo quando o programa está em execução;
não deve iniciar nem terminar uma execução. Enviar os dois valores é permitido
quando ambos são conhecidos. Os campos Previous... correspondentes são opcionais;
não bastam, por si só, para representar um novo ajuste. Não enviar campos de Feed
num ajuste de Spindle, nem o inverso. Campos específicos de outros tipos ficam null.
Um ajuste pode ser acompanhado de um novo contexto completo, que passa a vigorar
no mesmo instante e pode ser referenciado por ContextId.

Se for preciso obter um valor ajustado, a relação simples é programado ×
percentagem / 100, apenas quando o modo e os limites da CNC o permitem.
Os valores fornecidos pelo controlador devem ser preservados; não reconstruir
automaticamente a percentagem a partir do valor ajustado. Rotação programada
igual a zero, limites e arredondamentos podem impedir essa equivalência.

MachineState: `Idle`, `Running`, `Paused`, `Stopped`, `Alarm`, `Unknown`.
Unknown significa estado explicitamente desconhecido; null significa não enviado.
A tradução dos estados nativos cabe ao Driver. Os sinais concretos de início,
fim, cancelamento e subprogramas têm de ser acordados para cada controlador.
Estados não devem, por si só, criar ou terminar execuções sem essa regra.

ContextId é opcional nos restantes eventos. A ordem de chegada HTTP não garante
ordem causal: uma referência a contexto ainda não recebido fica pendente.
Tipos não suportados devem ser rejeitados explicitamente, sem descarte silencioso.

## Exemplo de evento com valor ajustado, sem percentagem (JSON)

```json
{
  "schemaVersion": 6,
  "eventId": "e1320313-d4ea-437c-bce0-4f367320a765",
  "machineId": "11111111-2222-3333-4444-555555555555",
  "driverSessionId": "f4a2af48-147e-4a36-87f2-f7d6023501c3",
  "sequence": 12,
  "occurredAtUtc": "2026-11-03T10:30:00.125Z",
  "executionId": "CNC-01-cycle-42",
  "category": "Adjustment",
  "occurrence": "SpindleAdjusted",
  "previousAdjustedSpindleRpm": 1200,
  "adjustedSpindleRpm": 1080
}
```

As propriedades required ajudam a construir os objetos; não substituem a
validação no endpoint, incluindo as regras condicionais por tipo de evento.
O exportador para a MA v315 será separado destes contratos de transporte.

## Exemplo de ajuste de avanço (C#)

```csharp
var feedAdjustment = new MachiningEvent
{
    EventId = Guid.NewGuid(),
    MachineId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
    DriverSessionId = driverSessionId,
    Sequence = nextSequence,
    OccurredAtUtc = DateTimeOffset.UtcNow,
    ExecutionId = "CNC-01-cycle-42",
    Category = EventCategory.Adjustment,
    Occurrence = EventOccurrence.FeedAdjusted,
    AdjustedFeedMmPerMin = 450,
    FeedOverridePercent = 90
};
```

Para JSON com propriedades camelCase, usar JsonSerializerOptions com
JsonSerializerDefaults.Web. As enumerações partilhadas declaram um conversor que escreve valores
numéricos. Preferir MachiningContractJson.Options para preservar também os campos null. A validação de campos e combinações está implementada no serviço.

## Classificação de qualidade, ao vivo, na análise ou pelo sistema

QualityClassification usa a seguinte escala. Os nomes originais dos níveis 1, 2 e 3 foram repostos;
a escala completa é a seguinte:

| Valor | Nome C#/JSON | Significado |
| --- | --- | --- |
| 0 | `Unclassified` | Sem classificação |
| 1 | `VeryPoor` | Muito má |
| 2 | `Poor` | Má |
| 3 | `Acceptable` | Aceitável |
| 4 | `Good` | Boa |
| 5 | `Excellent` | Excelente |

null significa que não foi fornecida classificação; Unclassified é um valor
explícito. Os identificadores C#/JSON foram repostos; são distintos dos rótulos apresentados na interface. O futuro exportador deverá converter os nomes JSON para os inteiros 0–5 esperados pela MA. Essa integração ainda não está implementada.

Uma alteração de qualidade é um evento: usa Category = Quality e
Occurrence = QualityClassificationChanged. Classification contém a nova qualidade;
PreviousClassification contém a anterior, quando conhecida. Uma primeira avaliação
também é uma alteração: pode partir de Unclassified ou de um valor desconhecido
(null). Repor Unclassified é igualmente uma alteração válida. Se os dois valores
forem conhecidos e iguais, não há alteração a emitir.
ClassificationSource é LiveOperator (input durante a maquinagem, através do
Driver), RecordingReview (introdução posterior na aplicação de gestão), ou
System (alteração automática, por exemplo por indicação da IA).
ClassifiedBy identifica o operador, revisor ou componente/modelo do sistema quando
conhecido e Message contém observações ou a justificação da alteração.
Uma indicação da IA que não tenha sido aplicada à classificação não constitui,
por si só, uma ocorrência QualityClassificationChanged.
Estes campos de avaliação ficam null nos restantes tipos de evento.

OccurredAtUtc é o instante da maquinagem a que se aplica a classificação.
ClassifiedAtUtc é o instante em que a pessoa ou o sistema efetuou a avaliação. Ambos têm
offset UTC zero. Na avaliação posterior, não usar a hora atual como instante da
maquinagem: a gestão deve converter a posição selecionada da gravação para o
instante original, usando o mapeamento temporal da execução. O futuro processador de execuções deverá
verificar a associação à execução e recusar um instante incompatível com ela.

A gestão e os componentes automáticos podem usar o mesmo contrato e endpoint com credencial própria e
DriverSessionId/Sequence como identificadores da sua sessão emissora. O nome
DriverSessionId é mantido por compatibilidade desta proposta; não autentica a
origem. O serviço deve autorizar a origem e validar a identidade por credencial.
Este mecanismo define o contrato; não altera ainda a aplicação de gestão existente.

Exemplo de classificação introduzida depois da gravação:

```json
{
  "schemaVersion": 6,
  "eventId": "74d5ae74-6137-48d5-838e-b4b925c1eca2",
  "machineId": "11111111-2222-3333-4444-555555555555",
  "driverSessionId": "d51d9870-1a7d-40a1-a947-d2ea66575bba",
  "sequence": 1,
  "executionId": "CNC-01-cycle-42",
  "occurredAtUtc": "2026-11-03T10:30:00.125Z",
  "category": "Quality",
  "occurrence": "QualityClassificationChanged",
  "previousClassification": "Acceptable",
  "classification": "Good",
  "classificationSource": "RecordingReview",
  "classifiedAtUtc": "2026-11-03T15:00:00Z",
  "classifiedBy": "operator-12",
  "message": "Stable machining and good surface finish."
}
```

Cada nova alteração gera um novo EventId, preservando o histórico. Reenviar a mesma
alteração conserva EventId e conteúdo. A mudança de Acceptable para Good e uma
mudança posterior para Excellent são dois eventos distintos, incluindo quando
introduzidos durante a revisão. Não substituir o evento anterior.

As ocorrências instantâneas representam alterações pontuais. ToolChange,
ToolMeasurement e AlarmRaised iniciam intervalos; a ocorrência seguinte,
normalmente, estabelece o fim do intervalo anterior. O contrato ainda não define remoção
de anotações nem a identificação da anotação a corrigir. Corrigir dados de um
evento já enviado é diferente de registar uma nova alteração e precisará de um
contrato próprio; não reutilizar o ID com conteúdo diferente.

## Velocidades medidas e esforço da máquina

Os valores programados, ajustados e medidos são independentes. Não preencher
ActualSpindleRpm ou ActualFeedMmPerMin calculando programado × override: os campos
Actual devem conter apenas leituras reais do controlador. null é desconhecido;
zero é uma leitura válida de máquina parada ou sem esforço.

S Power é o sinal do spindle. W Power é o sinal do eixo central/canal W, não é
uma unidade de watts. Os dois campos usam a percentagem fornecida pela CNC;
a base de referência, o significado exato (carga ou potência) e os limites devem
ser configurados/documentados para cada controlador. Não limitar automaticamente
a 100%, pois o controlador pode disponibilizar sobrecargas acima de 100%.
Os limites admissíveis e o eventual sinal dependem do sinal nativo da máquina.

Um ajuste de comando não implica uma alteração instantânea da medição: emitir
SpindleAdjusted/FeedAdjusted para o ajuste e as ocorrências Measurement para a
evolução medida. Estas ocorrências não iniciam nem terminam execuções.

Cada evento Measurement tem um único sinal principal. Os valores anteriores são
opcionais, mas não substituem o valor atual obrigatório. É permitida uma fotografia
simultânea de ActualSpindleRpm, ActualFeedMmPerMin, SPowerPercent e WPowerPercent
num evento de outro tipo, desde que tenham o mesmo instante de origem; são apenas
informação associada e não implicam quatro alterações. Não associar leituras antigas
a um evento atual. Se os instantes forem diferentes, emitir eventos separados.

O Driver deve definir a frequência de leitura e, se necessário, um limiar mínimo
de alteração para limitar o volume de eventos. Esse limiar não é imposto pelos
contratos e deve ser explícito na configuração de aquisição. Valores anteriores
referem-se à leitura reportada anterior do mesmo sinal, não ao valor programado.

Exemplo de alteração do esforço do spindle:

```csharp
var spindlePowerChange = new MachiningEvent
{
    EventId = Guid.NewGuid(),
    MachineId = Guid.Parse("11111111-2222-3333-4444-555555555555"),
    DriverSessionId = driverSessionId,
    Sequence = nextSequence,
    OccurredAtUtc = DateTimeOffset.UtcNow,
    ExecutionId = "CNC-01-cycle-42",
    Category = EventCategory.Measurement,
    Occurrence = EventOccurrence.SPowerChanged,
    PreviousSPowerPercent = 42,
    SPowerPercent = 58,
    ActualSpindleRpm = 1082,
    ActualFeedMmPerMin = 448
};
```

## Materiais e tipos de ferramenta

| Campo | Enumeração | Descrição livre complementar |
| --- | --- | --- |
| PartMaterial | WorkpieceMaterial | PartMaterialDesignation |
| ToolType | ToolType | ToolTypeDesignation |
| ToolMaterial | ToolMaterial | ToolMaterialDesignation |

As enumerações representam famílias; os campos Designation preservam a liga,
referência, classe específica ou descrição original. ToolMaterial refere-se à
aresta de corte/pastilha, não ao porta-ferramentas ou revestimento.

null significa não fornecido; Unknown significa explicitamente desconhecido;
Other significa conhecido mas não incluído na lista. Para Other, enviar a respetiva
Designation não vazia. Unknown é válido nestas três enumerações. Os valores
numéricos são explícitos e o JSON usa os respetivos valores numéricos, como nas restantes enumerações.
Não interpretar automaticamente textos antigos: a migração requer mapeamento.

Exemplo de propriedades num inicializador de MachiningContext:

```csharp
PartMaterial = WorkpieceMaterial.StainlessSteel,
PartMaterialDesignation = "AISI 316L",
ToolType = ToolType.EndMill,
ToolTypeDesignation = "4-flute end mill, diameter 10 mm",
ToolMaterial = ToolMaterial.CementedCarbide,
ToolMaterialDesignation = "Manufacturer carbide grade"
```
## Número de dentes ou navalhas

MachiningContext.ToolTeethCount indica o número de dentes, gumes ou navalhas da
ferramenta. É um inteiro opcional: null significa desconhecido e, quando enviado,
deve ser maior que zero. O valor é preservado no JSON completo em ma.Messages.Payload,
e, nesta versão, também na coluna ma.Contexts.ToolTeethCount com o esquema completo desta entrega.

Exemplo de propriedade C# no contexto: `ToolTeethCount = 4`.
No JSON: `"toolTeethCount": 4`. Uma mudança deste valor origina um novo contexto.
### Identificadores internos e rótulos da interface

A tabela anterior descreve os identificadores técnicos e o seu significado literal.
VeryPoor corresponde a Muito má, Poor a Má e Acceptable a Aceitável. Os nomes do
enum mantêm-se para apresentação; no JSON são usados os respetivos números, sem tradução.

## Estratégia, uso da ferramenta e parâmetros herdados da MA v315

| Campo C# | JSON | Unidade/valor |
| --- | --- | --- |
| Strategy | strategy | MachiningStrategy?; valor numérico no JSON; null quando ausente |
| ToolUsageTimeAtProgramStartMinutes | toolUsageTimeAtProgramStartMinutes | Minutos acumulados no início do programa |
| ToolCornerRadiusMm | toolCornerRadiusMm | Raio de canto em mm |
| ToolRemainingUsePercent | toolRemainingUsePercent | Percentagem restante, de 0 a 100 |
| StockXYMm | stockXYMm | Stock XY em mm |
| StockZMm | stockZMm | Stock Z em mm |
| IncrementXYMm | incrementXYMm | Incremento XY em mm |
| IncrementZMm | incrementZMm | Incremento Z em mm |

Todos são opcionais. Os campos numéricos aceitam zero, rejeitam valores negativos
e não finitos; a percentagem restante tem limite de 100%. ToolTeethCount continua
a exigir um inteiro positivo. O tempo de uso não é uma duração da gravação:
125,5 minutos representa, por exemplo, 02:05:30 já acumulados no início do programa.

Os contratos C# documentam o significado, unidades e origem dos campos. A persistencia integral em
JSON mantém todos estes valores. O script único de criação inclui também as respetivas colunas relacionais.


## Colunas relacionais completas

Os campos específicos de contexto e evento têm colunas em ma.Contexts e ma.Events.
Os dados comuns e a versão do contrato estão em ma.Messages. As vistas
ma.ContextDetails e ma.EventDetails permitem consultar todos os campos com os
nomes dos contratos. Ver [SQL_SETUP.md](SQL_SETUP.md) para o script único de criação.


## MachiningStrategy

Strategy usa agora MachiningStrategy? em vez de string. O JSON usa os valores numéricos: Roughing = 1, SemiFinishing = 2 e Finishing = 3. Unknown = 0; Other = 99. Inclui estratégias de desbaste, acabamento, fresagem, furação e torneamento; consultar MachiningStrategy.cs para a lista completa. Valores numéricos não definidos são rejeitados pela validação. Textos livres antigos devem ser mapeados para o enum antes do envio (Desbaste → Roughing; Semiacabamento → SemiFinishing; Acabamento → Finishing).

A projeção SQL e os metadados de gravação continuam a guardar o nome como texto, sem alteração do esquema SQL. A base PowerShell mantém-se na v362.
