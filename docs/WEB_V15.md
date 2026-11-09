# MachiningMonitor v15 — consultar e copiar chaves de Driver

Pacote completo baseado na v14 completa. Mantém a configuração em ProgramData, o acesso por utilizador/palavra-passe com recuperação por chave e a gestão de várias máquinas.

## Consultar a chave

Selecionar a máquina e carregar em **Chave do Driver**. O administrador que criou essa máquina pode consultar a chave e utilizar **Copiar chave** para a colocar na configuração do respetivo Driver. A consulta não altera nem invalida a chave. A janela limpa o campo quando é fechada.

Cada Driver continua a enviar a sua chave no cabeçalho `X-Api-Key` e o identificador da máquina nos dados de cada pedido. As sessões da página e as chaves dos Drivers mantêm permissões separadas.

As novas chaves são guardadas cifradas em `web-administration.json`, usando ASP.NET Data Protection e as chaves persistentes de `data\keys`. O hash continua a ser utilizado para autenticar os pedidos. A chave em claro não é escrita nos ficheiros de configuração. Só é devolvida em resposta autenticada ao administrador autorizado, com `Cache-Control: no-store`.

Preservar em conjunto `C:\ProgramData\MachiningMonitor\web-administration.json` e `data\keys`, mantendo as permissões e a conta Windows usadas pelo serviço. Não substituir as chaves de proteção nas atualizações da solução.

## Máquinas já criadas na v14

A v14 guardava apenas o hash da chave gerada. Não é possível reconstruir a chave original a partir desse hash. A página explica esta situação e permite **Gerar nova chave**, mediante confirmação.

Ao confirmar a substituição, a chave anterior deixa de autenticar pedidos imediatamente. Copiar a nova chave e atualizar o Driver. A nova chave passa a poder ser consultada posteriormente. Cancelar a confirmação mantém a chave anterior.

Também é possível substituir uma chave recuperável quando for necessário revogá-la. Se as chaves de proteção não permitirem decifrar uma chave guardada, a página avisa e permite a substituição explícita.

Chaves definidas manualmente em `Security:Clients` continuam guardadas apenas como hashes no ficheiro de segurança. A página não as recupera nem as substitui, evitando alterar silenciosamente chaves que possam ser partilhadas por várias máquinas.

## Palavra-passe da página

O mínimo passa a ser **8 caracteres**, tanto na página como na validação do serviço. As palavras-passe já definidas continuam válidas. Não foram acrescentados botões para limpar ou mostrar a palavra-passe, conforme a indicação final do utilizador.

## Atualizar e verificar

Parar o serviço, sobrepor a solução completa, compilar e reiniciar. A pasta ProgramData não é substituída. Não é necessário alterar o esquema SQL.

- Compilação sem avisos nem erros e sintaxe JavaScript validada.
- 54 verificações HTTP de administração: recuperação exata da chave, cifragem, persistência após reinício, restrições de acesso, substituição explícita de uma chave v14, revogação imediata da anterior e autenticação da substituta. Incluem uma palavra-passe com exatamente oito caracteres.
- 32 verificações de configuração/gravação e 217 verificações gerais.
- Navegador: chave guardada apresentada, botão Copiar com confirmação «Chave copiada», aviso de substituição e cancelamento verificados. A confirmação que geraria outra chave não foi executada no navegador; foi verificada nos testes HTTP isolados.
- Captura RTSP real e integração SQL não repetidas nesta versão; o motor de gravação e o esquema SQL mantêm-se.
