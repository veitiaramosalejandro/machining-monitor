# MachiningMonitor v14 — acesso web e máquinas centralizadas

Pacote completo baseado na v13 completa. PowerShell de referência: v319, sem alterações. Contratos HTTP v6 e esquema SQL mantidos.

## Acesso à configuração

1. Na primeira utilização, entrar com uma chave que tenha `CanConfigureRecording: true`.
2. Na secção **Acesso à configuração do serviço**, definir um utilizador, uma palavra-passe de pelo menos 12 caracteres e a respetiva confirmação. O botão **Guardar acesso** aplica estas credenciais ao serviço inteiro, independentemente da máquina selecionada.
3. Na próxima ligação, a página apresenta utilizador e palavra-passe.
4. Se esquecer os dados, escolher **Entrar com chave de acesso**, usar a chave administrativa original e guardar novas credenciais.

Guardar a chave administrativa num local seguro: ela continua válida como recuperação. A redefinição utiliza a chave do administrador que criou o acesso web. Se houver outros administradores com âmbitos diferentes, não podem apropriar-se desse acesso. As credenciais do utilizador herdam o âmbito e as permissões desse administrador.

A palavra-passe é guardada apenas como um hash PBKDF2-SHA256, com salt aleatório e 210 000 iterações. O ficheiro `web-administration.json` fica na raiz persistente, normalmente `C:\ProgramData\MachiningMonitor`. A palavra-passe não é exportada na configuração de gravação.

O acesso web usa uma sessão de oito horas, em cookie HttpOnly/SameSite Strict e Secure quando se usa HTTPS. Guardar novas credenciais invalida todas as sessões anteriores. Terminar acesso invalida a sessão atual; reiniciar o serviço invalida todas as sessões. Tentativas repetidas de palavra-passe incorreta são limitadas por endereço de origem. A chave administrativa permite a recuperação mesmo durante esse bloqueio.

HTTPS continua obrigatório fora de Development. As sessões web autenticam exclusivamente a configuração e a consulta na área `/api/recording`; não permitem enviar eventos ou contextos de Driver. Os pedidos de sessão exigem um cabeçalho próprio da página e rejeitam uma origem diferente.

## Adicionar máquinas

Na barra junto da seleção de máquina, escolher **Adicionar máquina** e introduzir um identificador único, até 128 caracteres. O identificador deve ser exatamente igual ao utilizado pelo Driver. Guardar primeiro eventuais alterações da máquina atual.

O serviço cria a máquina e uma chave exclusiva para o seu Driver, sem necessitar de reinício. A chave é apresentada uma única vez: copiá-la antes de fechar a janela. Só o hash da chave é persistido. O Driver envia esta chave no cabeçalho `X-Api-Key` de cada pedido e inclui o identificador da máquina nos dados enviados.

Cada chave gerada permite enviar dados apenas da respetiva máquina e não permite administrar a configuração. O administrador que criou a máquina passa a poder configurá-la. A nova máquina começa com a gravação automática desativada. Selecioná-la, configurar fontes/pasta/modo e só depois ativar e guardar.

Máquinas já existentes em `Security:Clients:MachineIds` continuam disponíveis com as permissões anteriores. Não são criadas máquinas duplicadas, incluindo diferenças apenas de maiúsculas/minúsculas. Não foi acrescentada eliminação de máquinas nesta versão. Para associar uma máquina nova a um Driver já existente, é necessário tratar explicitamente essa autorização no ficheiro de segurança; a criação pela página gera uma nova chave dedicada.

O serviço pode receber execuções e gravar várias máquinas em simultâneo. As câmaras e fontes RTSP podem estar em diferentes máquinas da rede. Uma fonte **local (Windows)** refere-se aos dispositivos acessíveis no computador onde corre o serviço central, e não ao computador que abriu o navegador ou ao computador do Driver.

## Buffer local

O campo foi retirado da página. Configurar em `Recording:AudioBufferMilliseconds` no ficheiro do serviço em ProgramData; valor predefinido: 50 ms, intervalo 0–2000 ms. Reiniciar o serviço após alterar este valor.

O worker utiliza sempre esse valor global ao iniciar a gravação. O campo antigo da configuração de máquina é conservado para compatibilidade com importações e versões anteriores, mas não altera o buffer efetivamente utilizado.

## Apresentação

- Cabeçalho: **CONFIGURAÇÃO DO SERVIÇO DE AQUISIÇÃO**.
- Removidos o título «Da execução à gravação», a frase introdutória sobre o Driver e o texto de rodapé.
- Novos controlos traduzidos em português e inglês.
- Restantes alterações de gravação, layout, proteção da eliminação e confirmação de palavras-passe mantidas.

## Atualizar

Parar a versão anterior, sobrepor a solução com o pacote completo, compilar e reiniciar. A raiz `C:\ProgramData\MachiningMonitor` e as configurações aí guardadas não são incluídas nem substituídas pelo pacote. Não apagar `data\keys`.

Para a primeira migração a partir de versões anteriores à v13, seguir também [WEB_V13.md](WEB_V13.md). Manter o mesmo UserSecretsId e a mesma identidade Windows durante essa migração.

## Verificação

- Compilação sem avisos nem erros e verificação da sintaxe JavaScript.
- 76 verificações de gravação, incluindo RTSP/FFmpeg real e persistência.
- 37 verificações HTTP de administração: credenciais, recuperação, hash de palavras-passe e de chaves, cookies, proteção de origem, invalidação de sessões, limitação de tentativas, criação de máquinas, isolamento de Drivers e persistência após reinício.
- 217 verificações gerais; integração SQL não repetida nesta versão.
- Sete gravações lidas pelos leitores originais da v319.
- Navegador: título, remoções, login por palavra-passe, alternativa por chave e tradução verificados. A criação pelo navegador não foi executada porque a revisão automática bloqueou a geração de credenciais nesse teste; a operação foi verificada pelos testes HTTP isolados.
- Não foi testada a captura de um dispositivo físico DirectShow nesta sessão.
