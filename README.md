# Copia comentada da v49

Comentarios de integracao do Driver em simulator/DriverSimulator e guia em docs/DRIVER_INTEGRACAO_V49.txt. Mantem o comportamento da v49.

# MachiningMonitor v49 — gravações recentes e reprodução de falhas parciais

**Novidade da v49:** Gravações recentes, nome do utilizador atual e indicação de
Apenas áudio apenas quando nunca existiu vídeo válido. Pacote compatível com
a atualização PowerShell v325, completa e baseada na v324, para duração total
e reprodução de pistas que terminam em momentos diferentes.

Mantém os logs persistentes e a integração como serviço Windows da v48.

**Novidade da v48:** logs persistentes com rotação diária ou a cada 10 MiB,
retenção de 30 ficheiros e scripts para instalar/desinstalar o serviço Windows.
Consultar [instruções de instalação](docs/WINDOWS_SERVICE_V48.txt).
Os scripts não eliminam configurações, gravações, chaves nem dados SQL.
Os scripts e as instruções também são incluídos na pasta publicada pelo Visual Studio.


**Novidade da v46:** cancelamento sem exceção de operação cancelada; atualização
a cada segundo, início real e duração hh:mm:ss; interrupções a laranja no simulador.
Uma câmara única selecionada noutra posição gera os segmentos principais esperados,
sem alterar a ordem guardada nem renumerar ficheiros durante as retomas.

**Novidade da v45:** as execuções concluídas com falhas apresentam Terminada com
erros, a laranja, numa coluna Estado mais larga. Sem falhas, mantêm Terminada.

**Novidade da v44:** campos Nome e Palavra-passe RTSP mais largos e Ganho menor;
verificação de 5 segundos por dispositivo, sem indicação de tempo na janela.
Durante o pedido, Cancelar interrompe a verificação; no fim volta a mostrar Fechar.

**Novidade da v43:** até 15 segundos por dispositivo, com novas tentativas
e avaliação independente das câmaras e do áudio. Uma fonte sem resposta não
invalida os dados recebidos das restantes.

**Novidade da v42:** coluna Estado mais larga, sem partir Interrompida;
simulador com texto ajustado à janela, nova linha por notificação e sem
repetir Gravação concluída no prefixo da mensagem final.

**Novidade da v41:** cada entrada do simulador tem data/hora completas e uma linha
própria. A mensagem final do serviço e a notificação para o Driver incluem todos
os dispositivos que falharam durante a gravação, mesmo os excluídos anteriormente.

**Novidade da v40:** o serviço guarda notificações de Estado e Informação,
com consulta autenticada por cursor. O simulador acrescenta todas as mensagens
ao histórico, incluindo mudanças de texto sem mudança de estado. A página
continua a mostrar a última informação. Integração: docs/DRIVER_NOTIFICATIONS_V40.md.

**Novidade da v39:** coluna Gravação ligeiramente mais larga, mantendo os segundos
e a unidade juntos. A Informação acompanha a mensagem mais recente e conserva
a mensagem final, sem voltar a acrescentar os avisos antigos de continuação.

**Novidade da v38:** na janela de disponibilidade, os dispositivos disponíveis
aparecem a verde e os indisponíveis a laranja.

**Novidade da v37:** opção por máquina, ativa por defeito, para continuar com as
fontes disponíveis e interromper por indisponibilidade apenas quando nenhuma responde.
Avisos identificam os dispositivos que falharam e a possível falta de dados.
O simulador reconhece os estados terminais e liberta um novo início.
A retoma preserva os blocos e regista as partes e eventuais lacunas na mesma execução.
Ver LEIA-ME_v37.txt para os limites de continuidade e o tratamento de outros erros.

**Novidade da v36:** mensagens de falha sem referência ao componente técnico,
com as razões identificadas e ligação Consultar log quando necessário.
A simplificação também abrange a apresentação das mensagens antigas.

**Novidade da v35:** Blocos de gravação no último campo da secção; falhas
identificam pelo nome as fontes sem resposta numa verificação após a falha.
Se a causa não for confirmada, Informação remete para o log, com ligação
para o consultar na página e ocultação de endereços RTSP e autenticação.

**Novidade da v34:** botão Verificar disponibilidade antes de Guardar configuração,
resultados por câmara e áudio sem guardar nem criar gravações. É possível guardar
sem câmaras ou áudio, após confirmar o aviso para as fontes necessárias ao modo.
Retirada a frase sobre as confirmações de evento e gravação.

**Novidade da v33:** Informação mostra o sucesso quando a gravação termina sem
outra mensagem; Estado, Início e Gravação ficam mais compactas para alargar Informação.

**Novidade da v32:** eliminar uma máquina exige a palavra-passe do utilizador
da página. Retirada a indicação da versão de configuração da máquina.

**Novidade da v31:** peças com referências como `800-2` e operadores como
`Operador 1`, mantendo a variação entre simulações.

**Novidade da v30:** cada nova simulação gera dados de contexto variados,
mantendo o programa indicado. O contexto fica inalterado durante a gravação.

**Correção da v29:** o evento ExecutionStarted aparece no instante zero da
gravação, mantendo a identidade e a data/hora originais do pedido do Driver.

**Novidade da v28:** cada execução simulada inclui o programa indicado e preenche
o contexto com dados fictícios de peça, ferramenta e parâmetros. O programa é
preservado também em contexts.json, incluindo o campo usado pelo leitor v319.

**Novidade da v27:** a lista apresenta o nome da gravação em vez do ID e inclui
Limpar lista, com confirmação, preservando ficheiros, histórico e gravações ativas.

**Novidade da v26:** novas gravações em `Nome da máquina\AAAAMMDD_hhmmss`,
preservando os espaços e retirando os hashes e identificadores dos nomes das pastas.

**Novidade da v25:** o DriverSimulator abre uma janela para iniciar/parar a
execução simulada, mostrar o estado do serviço e recuperar os campos guardados.
A chave é persistida cifrada para a conta Windows. Ver
[DRIVER_SIMULATOR_V25.md](docs/DRIVER_SIMULATOR_V25.md).

**Novidade da v24:** projeto e aplicação de simulação renomeados para
`DriverSimulator`. A solução e os exemplos utilizam o novo nome.

**Novidade da v23:** executar no Visual Studio inicia o serviço sem abrir o
browser. Para configurar, aceder manualmente a `https://localhost:7243/recording`
ou ao endereço definido em `Urls` na configuração persistente.

**Novidade da v22:** Ctrl+Alt+P mostra/oculta a secção de compatibilidade,
inicialmente oculta. Retirada a frase sobre reprodução no gestor PowerShell.

**Correção da v21:** aceita a opção booleana RequirePasswordForDeletion importada
da v319 sem a confundir com credenciais. O resultado da gravação passa também a
aparecer junto dos botões na barra inferior. Ver LEIA-ME_v21.txt.

**Novidade da v20:** Terminar acesso à direita de Guardar configuração na barra
inferior; retirada a frase sobre o controlo pelo Driver.

**Novidade da v19:** campos de login compactos e mensagem de acesso inválido
à direita do botão Ligar, com adaptação a janelas estreitas.

**Correção da v18:** ao terminar o acesso, o utilizador anterior é removido
do formulário de login, juntamente com a palavra-passe, a chave e o tooltip.

**Novidade da v17:** cabeçalho «CONFIGURAÇÃO DO SERVIÇO DE AQUISIÇÃO E GRAVAÇÃO»,
com a bolinha verde antes do descritivo na segunda linha. Mantém a v16 completa.

**Novidades da v16:** o serviço pode iniciar apenas com o administrador e sem
máquinas. A página permite eliminar máquinas herdadas ou criadas pela web,
com confirmação, preservação dos dados e bloqueio se houver gravação em curso.
Ver [WEB_V16.md](docs/WEB_V16.md).

**Novidades da v15:** consultar e copiar a chave da máquina selecionada, guardar
novas chaves cifradas, substituir chaves antigas mediante confirmação e aceitar
palavras-passe de acesso com um mínimo de oito caracteres. Ver [WEB_V15.md](docs/WEB_V15.md).

**Novidades da v14:** utilizador/palavra-passe com recuperação pela chave, adição
de máquinas na página com chave de Driver exclusiva, buffer configurado apenas
no ficheiro do serviço e apresentação simplificada. Ver [WEB_V14.md](docs/WEB_V14.md).

**Atualização v13:** volume compacto junto ao dispositivo, ganho apenas nas fontes
RTSP, página adaptada à largura do navegador e definições persistentes em
`C:\ProgramData\MachiningMonitor`. Consultar [WEB_V13.md](docs/WEB_V13.md), incluindo
a migração inicial dos User Secrets e dos dados anteriores. Após essa migração,
as configurações da instalação são alteradas no ficheiro externo.

Solução C#/.NET 10 para Visual Studio 2026. Mantém os contratos v6 e acrescenta
receção HTTP, autenticação por aplicação/máquina, validação, fila local persistente
e transferência automática para uma base de dados SQL Server própria. A v10 controla
diretamente a gravação por eventos do Driver e inclui a página `/recording`.

**Começar pela v10:** [Gravação, configuração web e migração gradual](docs/RECORDING_V10.md).
Base completa: serviço v9 + aplicações PowerShell v319. Não são necessários pacotes
de diferenças e o serviço não executa PowerShell para gravar.

## Novidades da v12

Seleção unificada de áudio local/RTSP, tooltips de valores cortados, triângulos de
ordenação das câmaras, confirmação e proteção da eliminação, confirmação de
palavras-passe em branco e recurso a apenas áudio quando todas as câmaras falham.
Ver [WEB_V12.md](docs/WEB_V12.md). Pacote completo baseado na v11; PowerShell v319
mantém-se como referência.

## Novidades da v11

Escolha de português/inglês no topo, botão Aplicar idioma com tradução imediata
sem recarregar nem perder campos em edição, alinhamento vertical dos controlos e
indicação clara da versão da configuração. Ver [WEB_V11.md](docs/WEB_V11.md).

## Abrir e executar

1. Extrair toda a pasta MachiningMonitor e abrir MachiningMonitor.slnx.
2. Definir MachiningMonitor.Service como projeto de arranque.
3. Na primeira execução, manter a ligação SQL e as aplicações autorizadas nos User Secrets atuais para a migração. Depois disso, configurar em `C:\ProgramData\MachiningMonitor\appsettings.Local.json`, conforme [WEB_V13.md](docs/WEB_V13.md).
4. Numa base vazia, executar database/001_CreateMachiningMonitor.sql e iniciar o perfil MachiningMonitor.
5. Abrir /recording para configurar a gravação; /docs continua disponível em Development para testar a API.

Os passos completos e os exemplos de configuração estão em [OPERATIONS.md](docs/OPERATIONS.md).
O pacote não inclui credenciais nem instala serviços automaticamente.

## Projetos

| Projeto | Função |
| --- | --- |
| MachiningMonitor.Contracts | Contextos, eventos e enumerações partilhados |
| MachiningMonitor.Service | API, SQLite local, transferência SQL Server e diagnóstico |
| DriverSimulator | Exemplo de envio de contexto e nove eventos pelo Driver |
| MachiningMonitor.Checks | Verificações automatizadas locais, HTTP e SQL Server |

## API

| Método | Endpoint | Função |
| --- | --- | --- |
| POST | /api/v6/contexts | Receber um contexto completo |
| POST | /api/v6/events | Receber um evento |
| GET | /api/v6/messages/{id} | Consultar o recibo e o estado da transferência |
| GET | /health/live | Verificar se o processo responde |
| GET | /health/ready | Verificar SQL e fila das máquinas autorizadas |
| GET | /docs | Consola interativa, apenas em Development |
| GET | /openapi/v1.json | Especificação OpenAPI, apenas em Development |

Os endpoints autenticados exigem X-Api-Key e HTTPS em produção.
HTTP 202 confirma persistência local (queued); HTTP 200 confirma persistência SQL
(stored). Reenvios idênticos mantêm a identidade e devolvem duplicate=true.
Não confundir estes recibos com estado da gravação ou processamento das execuções.

## Continuidade

Os pedidos são guardados primeiro numa fila SQLite local com transação durável.
O worker transfere-os para SQL Server e tenta novamente após falhas. Um reinício
retoma a fila; identidades únicas evitam duplicação após um commit SQL incerto.
O armazenamento principal é SQL Server; SQLite serve a continuidade local.

A fila tem limite de mensagens pendentes e conserva os registos entregues para
deduplicação. Esta versão ainda não implementa limpeza automática. A pasta da fila
precisa de disco persistente e monitorização. Os detalhes estão em OPERATIONS.md.

## Simulador

Na raiz da solução, configurar uma chave autorizada para CNC-01 e LiveOperator:

```powershell
$env:MACHININGMONITOR_API_KEY = 'CHAVE_CONFIGURADA_NO_DRIVER'
dotnet run --project simulator/DriverSimulator -- https://localhost:7243 CNC-01
```

O simulador usa pedidos reais HTTP, preserva o conteúdo nos reenvios e não envia
comandos à CNC. Não tem fila em disco: o Driver de produção deve conservar as suas
próprias mensagens até receber a confirmação pretendida.

## Documentação e validação

- [Configuração, SQL Server, Windows e Linux](docs/OPERATIONS.md)
- [Contratos v6 e regras dos eventos](docs/CONTRACTS.md)
- [Comparação dos 27 campos do contexto com a MA v315](docs/MA315_CONTEXT_PARITY.md)
- [Execução dos testes e resultados](docs/VALIDATION.md)
- [Exemplos de pedidos no Visual Studio](service/MachiningMonitor.Service/Requests.http)
- [Script único de criação](database/001_CreateMachiningMonitor.sql)
- [Instruções para a base vazia](docs/SQL_SETUP.md)

Consultar [VALIDATION.md](docs/VALIDATION.md) para os resultados desta entrega.
A instalação como serviço Windows e a execução Linux precisam de validação no destino.

O Driver inicia/finaliza a captura com ExecutionStarted, ExecutionCompleted e
ExecutionAborted. Os ficheiros permanecem compatíveis com o gestor v319. A migração
de visualização, reprodução e gestão para o navegador fica para fases seguintes.
