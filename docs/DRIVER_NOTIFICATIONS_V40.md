# Notificações da gravação para o Driver

A partir da v40, cada alteração de Estado ou Informação fica guardada no serviço,
com identificador sequencial e data/hora UTC. A atualização do estado e a sua
notificação são guardadas na mesma transação. Guardar novamente o mesmo estado
e texto não cria uma notificação duplicada. Mensagens diferentes com o mesmo
estado, por exemplo duas falhas durante a gravação, criam notificações distintas.

O envio de início e fim continua nos pedidos existentes da API v6. A receção das
notificações faz-se por consultas HTTP autenticadas; não existe ligação push.

## Consulta

`GET /api/recording/notifications/{machine}/{execution}?after=0&limit=100`

Utilizar `X-Api-Key` com a chave do Driver da máquina e codificar os identificadores
no URL. O Driver só pode consultar máquinas abrangidas pela sua chave.

Resposta JSON:

```json
{
  "items": [
    { "id": 21, "atUtc": "2026-11-06T14:00:00Z", "state": "recording", "detail": "O dispositivo falhou: ..." }
  ],
  "nextCursor": 21,
  "hasMore": false
}
```

Na primeira consulta de uma execução, usar `after=0`. Processar `items` por ordem
de `id`, conservar as mensagens no histórico e guardar o último identificador
processado. Nas consultas seguintes, enviar esse identificador em `after`.
Se `hasMore=true`, pedir a página seguinte. O limite predefinido é 100 e o máximo
é 200. Um cursor negativo ou um limite fora de 1–200 é recusado com 400.
Uma execução ainda não existente devolve 404; repetir depois de o início ser
processado. A ausência de novas mensagens devolve uma lista vazia, sem avançar
o cursor. Uma consulta fora das máquinas autorizadas devolve 403.

O Driver deve repetir consultas que falhem e só avançar o seu cursor depois de
processar as mensagens recebidas. Repetir uma consulta com o mesmo cursor devolve
as mesmas notificações: o cliente deve evitar duplicações pelo identificador.
Para recuperar depois de fechar o Driver, pode persistir cursor e histórico ou
recomeçar em zero e reconstruir o histórico da execução.

## Simulador

O DriverSimulator consulta o estado e as notificações aproximadamente de 1,5 em
1,5 segundos. Acrescenta ao registo todas as notificações novas, com a data/hora
do serviço, mesmo quando o estado continua A gravar. Recupera mensagens guardadas
entre consultas e repete páginas após erros, sem descartar as anteriores.
A página de configuração mantém apenas a última Informação.

As notificações ficam no recordings.db em ProgramData, sobrevivem ao reinício
do serviço e à limpeza da lista de execuções recentes. A atualização cria a tabela
automaticamente, sem apagar dados existentes. Não reconstrói mensagens históricas
que versões anteriores não guardaram. Para um serviço antigo sem este recurso,
o simulador apresenta as alterações que observar no estado e texto atuais, sem
poder recuperar mensagens já substituídas entre consultas.

## Atualização v41

A notificação final inclui o resumo de todos os dispositivos que falharam durante
a execução, mesmo quando foram excluídos antes da última falha. O simulador mostra
cada notificação numa linha, com data/hora local completa (DD/MM/AAAA HH:mm:ss).
O formato da API e a utilização do cursor mantêm-se.

## Apresentação no simulador v42

Cada notificação começa numa nova linha com data/hora. O texto longo ajusta-se
à largura da janela, podendo ocupar várias linhas visuais, sem scroll horizontal.
O nome do estado não é repetido quando a mensagem já o inclui.
