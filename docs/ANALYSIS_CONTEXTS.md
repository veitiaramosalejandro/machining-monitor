# Contextos enviados ao Analyzer

Em tempo real, o Serviço recebe eventos do Driver e aplica `ContextProjection` ao contexto inicial de `ExecutionStarted`. Cada contexto inicial ou atualizado é enviado ao Analyzer. O evento de fim termina a sessão sem retransmitir o evento.

Na reprodução, o Gestor calcula o contexto correspondente à posição do leitor e entrega-o ao Serviço. O Serviço encaminha apenas esse contexto para o Analyzer, mantendo a posição no envelope de transporte.

Em ambos os modos, `analysis.data` contém `sessionId`, `sequence`, `kind: "context"`, `data` (o objeto de contexto diretamente) e `positionSeconds`. Não existe um invólucro com `Context`, `Events` ou `Message`.

O Analyzer aceita apenas dados do tipo `context` com um objeto JSON. Cada receção aceite escreve `Contexto recebido` na consola, com sessão, sequência, origem e posição. Um reenvio idêntico é confirmado e indicado novamente; um reenvio em conflito é rejeitado.

`analysis.start`, `analysis.stop`, `analysis.ping` e `analysis.heartbeat` continuam a controlar a sessão e o áudio; não transportam os eventos de maquinagem.

## Contrato único na v125

Nos dois modos, `data` é um `MachiningContext`, com todos os campos em camelCase, incluindo os valores `null`. O Serviço usa `AnalysisContextJson` para serializar ambos os fluxos e o Analyzer usa o mesmo contrato para ler e validar os contextos.

`PlaybackContextMapper` converte o formato do Gestor para a classe. Os campos aninhados da ferramenta, dos parâmetros, dos stocks e dos incrementos são mapeados sem alterar as unidades. Enums e designações são preservados separadamente. Designações de materiais de gravações anteriores são conservadas no campo de designação com categoria `Other`, quando não representam um valor do enum.

Quando não existem no contexto recebido, o identificador do contexto é derivado da sessão e sequência; a sessão do Driver usa a sessão de reprodução; a sequência usa a sequência recebida; e o instante usa `sentAtUtc`, ou o início da sessão. São metadados da reprodução, não uma inferência do instante original da maquinagem. MachineId e ExecutionId são definidos pela sessão autorizada.

O diagnóstico mantém um contexto anterior por sessão. O primeiro lista todas as propriedades da classe e o valor atual. Os seguintes mostram só as alterações, incluindo as transições de e para `null`. O nome apresentado é o nome da propriedade C#.

## Reprodução sem contextos repetidos (v126)

O Serviço compara cada `MachiningContext` com o último confirmado na mesma sessão. A comparação cobre todos os valores, exceto `ContextId`, `Sequence` e `OccurredAtUtc`, que são metadados da captura do contexto. A posição de reprodução e `sentAtUtc` também não causam envios de dados. Uma mudança real, incluindo o regresso a um valor anterior ou a limpeza para `null`, envia um novo contexto.

Enquanto o conteúdo se mantém, `analysis.heartbeat` confirma a continuidade da sessão e a disponibilidade do áudio sem um novo `analysis.data`. O áudio interrompido continua a produzir `audioReconnecting`. Um contexto só é guardado na cache depois da confirmação; falhas são repetíveis. Ao reabrir a ligação e anunciar a sessão novamente, o contexto confirmado é reposto uma vez para restaurar o Analyzer.

## Pausa com sessão preservada (v127)

O pedido Gestor → Serviço tem o indicador de transporte `paused`. Este não faz parte do `MachiningContext` nem é enviado ao Analyzer como contexto. Quando está ativo, o Serviço renova a sessão com o contexto já confirmado e ignora alterações ao snapshot recebido até à retoma. Um pedido de pausa não cria uma sessão nova.

O Gestor envia a confirmação pausada aproximadamente uma vez por segundo, com o mesmo token e identificador. O temporizador da aplicação continua a renovação quando um editor modal impede o temporizador do leitor de correr. Na retoma, relê o contexto inicial e calcula o contexto da posição atual. O Serviço aplica a comparação da v126 para evitar um envio se os valores forem iguais.

Paragem, fecho, navegação no tempo e as regras existentes de validade do acesso e recuperação de falhas continuam a aplicar-se. A pausa manual não desencadeia uma paragem nem revoga o token.

## Apresentação inicial na consola (v128)

A lista inicial é filtrada por uma lista explícita de 28 propriedades: dados gerais e notas; identificação, material, geometria e dados de utilização inicial da ferramenta; stocks, incrementos e velocidades programadas. Não lista os campos de controlo, ajustes, velocidades ajustadas, leituras reais, esforços, estados, qualidade ou uso corrente.

O filtro só afeta a apresentação do primeiro contexto de cada sessão. Os dados enviados ao Analyzer continuam a corresponder ao `MachiningContext` completo. Nos contextos seguintes, o diagnóstico continua a indicar qualquer campo alterado com o valor anterior e o atual.

## Campos de controlo ocultos (v129)

A lista de campos do diagnóstico exclui sempre `SchemaVersion`, `Simulation`, `ContextId`, `MachineId`, `DriverSessionId`, `Sequence`, `OccurredAtUtc` e `ExecutionId`, tanto no primeiro contexto como nos seguintes. O cabeçalho de receção identifica a sessão separadamente.

As diferenças dos outros campos continuam no formato `Campo: anterior -> atual`. Leituras reais, esforços, estados e ajustes mantêm-se no diagnóstico quando mudam depois do contexto inicial. Os dados transmitidos ao Analyzer continuam completos.

## Cabeçalho e notas legíveis (v130)

A linha `Contexto recebido` apresenta apenas a sessão e a origem, sem sequência nem posição. O filtro da v129 exclui os campos de controlo da lista inicial e das diferenças.

Os textos usam os caracteres Unicode reais. `Notes` apresenta o seu conteúdo diretamente, com as quebras de linha em linhas de continuação indentadas, preservando a indicação de valor anterior e atual. Isto só altera a consola; a serialização do contexto no transporte é mantida.

## Identificador da sessão apenas no início (v131)

O identificador é apresentado uma vez na mensagem `Início de receção de dados | Sessão: …`. As linhas de contexto, diferenças de campos, áudio, fim e interrupção deixam de o repetir. Os timestamps da consola e a indicação de origem são mantidos.

Esta alteração é de apresentação: o protocolo e a comparação dos contextos continuam separados por sessão.

## Enumeráveis numéricos (v132)

`AnalysisContextJson.Options` usa o contrato partilhado `MachiningContractJson.Options`. Os sete campos enumeráveis de `MachiningContext` são números JSON, ou `null`. `qualityClassification: 4` é desserializado para `QualityClassification.Good`. Strings, números, identificadores, datas e campos anuláveis mantêm os tipos definidos na classe.

O Driver usa as mesmas regras para `MachiningEvent` e o contexto inicial de `ExecutionStarted`, incluindo a preservação das propriedades `null`. `Occurrence` é um número; os valores enum de `Value` preparados com os tipos partilhados são números. O Serviço aplica estes valores a contextos tipados e às colunas SQL.

Na consola, os valores enum são apresentados como `4 (Good)`. O nome é apenas um rótulo de apresentação e não um campo textual no JSON enviado.

## Eventos de fronteira e indentação (v133)

Na v144, apenas ExecutionStarted.Value transporta o contexto completo. ExecutionCompleted.Value e ExecutionAborted.Value são null. O Driver envia os eventos atómicos de estado e atividade para Idle; o Serviço conserva os restantes valores atuais e, quando ambos são Idle, confirma um único contexto final antes da paragem. Os gestores mantêm a leitura dos formatos antigos, sem aplicar contextos finais vazios/desatualizados sobre os valores em vigor.

O Serviço espera pelos estados de fecho para enviar o contexto inativo antes de terminar a análise; mantém-se o prazo de 30 segundos após conclusão/aborto para produtores antigos que não os enviam. Na consola, as linhas de campos recebem quatro espaços de indentação, enquanto o cabeçalho de receção fica sem essa indentação.

## Aborto com estados inativos (v134)

`ExecutionAborted` passa a seguir a regra de `ExecutionCompleted`: o Driver guarda na mesma transação os eventos seguintes de estado e atividade, ambos com `Idle` (1). Conservam o timestamp da ocorrência principal e usam sequências consecutivas. Os reenvios conservam os identificadores sem duplicação.

O Serviço aguarda estes estados antes do fecho da análise, aplicando o mesmo limite de espera já existente. O Analyzer apresenta `Sessão terminada` no encerramento explícito.


## Fecho confirmado, sem limite de dois segundos (v135)

Esta regra substitui a espera limitada descrita nas versões anteriores. Após `ExecutionCompleted` ou `ExecutionAborted`, o Serviço só envia `analysis.stop` depois de receber a confirmação do Analyzer para um contexto da mesma execução com `MachineState.Idle` e `MachineActivity.Idle`. A chegada de apenas um dos estados não basta. Não existe prazo de dois segundos para terminar a sessão.

Falhas de comunicação mantêm o fecho pendente e são repetidas. A confirmação do contexto final fica guardada durante as tentativas de `analysis.stop`, evitando reenviar dados a uma sessão que já aceitou o fecho. O cache de contextos distingue máquina, sessão do Driver e execução, para não misturar execuções sobrepostas.


## Fecho automatico ao fim de 30 segundos (v136)

Substitui a espera indefinida da v135. O evento de conclusao ou aborto inicia um prazo de 30 segundos, que nao e renovado nas repeticoes. A confirmacao do contexto final Idle/Idle continua a permitir o fecho imediato. Ao expirar o prazo, o Servico regista um aviso e tenta enviar o comando de terminar; remove a sessao local mesmo que esse envio falhe. O Analyzer conserva a sua expiracao independente por inatividade quando o comando nao pode ser entregue.

A verificacao do prazo ocorre antes do reenvio de mensagens, para que uma falha persistente na entrega do contexto nao impeca a limpeza automatica.
