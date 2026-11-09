# DriverSimulator — janela de início e paragem

O projeto DriverSimulator passa a abrir uma janela Windows quando é executado sem argumentos. O serviço MachiningMonitor continua a correr separadamente e não abre o browser automaticamente.

## Testar no Visual Studio

1. Abrir MachiningMonitor.slnx.
2. Nas propriedades da solução, selecionar projetos de arranque múltiplos.
3. Definir MachiningMonitor.Service e DriverSimulator como Iniciar. Manter os restantes sem ação de arranque.
4. Executar e aguardar que a consola do serviço indique que está a escutar.
5. Na primeira utilização do simulador, preencher o endereço do serviço, o identificador exato da máquina, a Chave do Driver dessa máquina e o nome do programa simulado.
6. Carregar em Iniciar gravação e, quando pretender terminar, em Parar gravação.

O endereço normal do perfil é https://localhost:7243. Utilizar o endereço efetivo do serviço se tiver sido alterado. O certificado HTTPS deve ser válido e de confiança; o simulador não desativa a verificação dos certificados.

A chave usada aqui é a Chave do Driver obtida na página de configuração para a máquina selecionada. Não é a chave administrativa de recuperação. O identificador da máquina tem de corresponder exatamente ao configurado no serviço.

## Campos guardados

O endereço, a máquina, o programa e a chave são guardados automaticamente e carregados ao abrir novamente a janela. Não é necessário voltar a introduzi-los em cada teste.

Destino normal:

```text
C:\ProgramData\MachiningMonitor\DriverSimulator\<identificador da conta Windows>\settings.json
```

A chave é guardada cifrada com DPAPI CurrentUser, associada à conta Windows. Não é guardada em texto simples, nem nos argumentos de execução, nem no registo de operações. Outra conta Windows terá as suas próprias definições. Se a chave não puder ser decifrada, o simulador pede que seja novamente introduzida. Não copiar o ficheiro como forma de partilhar a chave com outra conta.

É necessária permissão de escrita na pasta. Se não for possível guardar, aparece um aviso no registo; a operação de simulação pode continuar, mas os dados podem não ser recuperados na execução seguinte. Para instalações com um diretório de dados diferente, DRIVERSIMULATOR_HOME permite selecionar outra pasta de definições.

## Funcionamento

O botão Iniciar envia um contexto de programa e ExecutionStarted. O botão Parar envia ExecutionCompleted para a mesma execução. O simulador consulta o estado comunicado pelo serviço para distinguir o pedido aceite de uma gravação efetivamente em curso.

A máquina tem de ter as fontes configuradas e Ativar nesta máquina guardado no serviço. O FFmpeg tem de estar acessível ao serviço. A execução da máquina é simulada, mas a gravação das fontes configuradas é real. Não são enviados comandos à máquina CNC.

Durante uma execução, os campos ficam bloqueados para evitar enviar o fim para outra máquina ou com outra chave. Se um pedido não for confirmado, é possível repeti-lo; a repetição conserva o identificador, a sequência e o conteúdo do pedido original para evitar duplicar a execução. A confirmação de início sem resposta não deve ser interpretada como garantia de que o serviço não o recebeu.

Ao fechar com uma execução sem fim confirmado, o simulador pergunta se deve enviar o fim antes de fechar. Se optar explicitamente por fechar sem enviar o fim, uma gravação em curso poderá continuar no serviço. Uma paragem brusca do processo também não garante o envio do fim. Este simulador não substitui a fila persistente exigida para um Driver de produção.

O modo automático anterior mantém-se quando são passados os argumentos de endereço, máquina e duração. A janela é o comportamento normal sem argumentos; também pode ser pedida com --gui. No modo automático, a chave continua a ser lida de MACHININGMONITOR_API_KEY.

## Verificação

- Solução compilada sem avisos nem erros.
- 15 verificações do simulador: início/fim manuais, identidades preservadas após erros, leitura do estado, fim idempotente e recuperação das definições e da chave cifrada.
- Integração com o serviço real de teste: contexto, início e fim aceites com a chave de Driver da máquina.
- 38 verificações de gravação/configuração, 74 de administração e 217 verificações gerais passaram. Captura RTSP real e integração SQL não repetidas nesta versão.
- Janela aberta e início/fim confirmados no serviço isolado. A gravação estava desativada nessa máquina de teste, e esse estado foi corretamente apresentado. A verificação visual foi interrompida pelo utilizador com Escape antes do teste de reabertura e da captura final de imagem. A recuperação das definições foi verificada pelos testes automáticos.
