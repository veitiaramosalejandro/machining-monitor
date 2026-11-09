# Configuração de áudio e câmaras — v12

Pacote completo construído a partir do pacote integral da v11, sem depender de
ficheiros de diferenças. Mantém a aplicação PowerShell v319 como referência.

## Idioma e apresentação

O título é sempre Idioma/language. Escolher English muda imediatamente o botão
para Apply; escolher Português muda-o para Aplicar. Só clicar nesse botão traduz
a página. O cabeçalho deixa de mostrar a versão do serviço.

Campos de texto, números, listas e caixas de texto cujo conteúdo esteja cortado
mostram o valor completo no tooltip ao apontar ou focar o campo. As palavras-passe
continuam protegidas e não são reveladas em tooltips.

A opção Gravar apenas áudio se todas as câmaras falharem fica centrada em relação
aos campos da mesma linha.

## Câmaras

A ordenação usa triângulos sobrepostos. Subir está desativado na primeira posição
e descer na última. Com uma única câmara, ambos estão desativados.

Eliminar exige confirmação. Uma câmara marcada em Usar não pode ser eliminada:
é apresentado um aviso para a desmarcar primeiro. Cancelar não altera a lista.
As alterações da lista só são persistidas ao guardar a configuração.

No arranque de uma gravação de câmaras + áudio externo, com a opção de recurso
ativada, sondam-se as câmaras selecionadas. Se algumas falharem, gravam-se as que
estiverem disponíveis, juntamente com o áudio externo. Apenas se todas falharem
se usa o modo apenas áudio. A seleção guardada não é apagada: a exclusão aplica-se
à fotografia dessa gravação. O resultado é indicado no estado da execução.

O campo de configuração AllowAudioOnlyFallback mantém o nome por compatibilidade,
mas passa a ter esta regra de todas as câmaras, em vez de qualquer câmara.

## Áudio externo

- Origem do áudio mantém a escolha Local / RTSP.
- Dispositivo de áudio é uma lista: dispositivos locais detetados quando a origem
  é Local, ou fontes RTSP guardadas quando é RTSP.
- O identificador do dispositivo deixa de ser um campo visível.
- O ganho local surge imediatamente à direita da lista apenas em modo Local.
  A configuração guardada é mantida ao alternar a origem.
- URLs, utilizadores, palavras-passe e ganhos RTSP são editados apenas na tabela.
  Os campos RTSP repetidos e o botão Usar deixam de existir.
- Adicionar fonte fica por cima da tabela, à direita.
- Alterar a lista ou o perfil selecionado mantém a origem ativa sincronizada com
  as definições de captura. Configurações antigas com uma única origem RTSP são
  incorporadas na lista, preservando a credencial existente para o mesmo endpoint.

Eliminar uma fonte RTSP exige confirmação. A fonte escolhida em Dispositivo de áudio,
quando a origem é RTSP, não pode ser eliminada: escolher outra fonte primeiro.
Um perfil RTSP que não esteja atualmente selecionado pode ser eliminado após
confirmação. Cancelar mantém o perfil e todas as alterações em edição.

## Importação e palavras-passe

Ao importar, RecordingsPath é usado como pasta de gravações. Tem precedência mesmo
se o ficheiro também contiver RecordingsDirectory. As credenciais protegidas da
conta Windows antiga continuam a exigir reintrodução, conforme a versão anterior.

É permitido guardar palavras-passe vazias. Se houver alguma credencial realmente
vazia numa câmara ou perfil RTSP, é mostrado um aviso com duas opções:

- Sim, guardar: guarda as definições tal como estão, incluindo os valores vazios.
- Não, corrigir: fecha o aviso e mantém todos os campos em edição.

Uma palavra-passe já guardada, mantida através do campo com indicação Guardada,
não conta como vazia. Limpar explicitamente o campo/credencial remove-a após guardar.

## Atualização

Abrir e compilar a solução completa, depois reiniciar o serviço. O UserSecretsId,
a pasta de dados e o propósito Data Protection são mantidos. Não é preciso recriar
SQL, chaves ou User Secrets. Preservar os dados da instalação e appsettings.Local.json.

## Verificação desta entrega

- Compilação sem erros nem avisos; JavaScript verificado com Node.
- 217 verificações existentes passaram; 67 verificações de gravação/configuração
  passaram, incluindo RTSP/FFmpeg reais com SQL indisponível.
- Leitores originais da v319 aceitaram os contextos, eventos e metadados das 7
  pastas de gravação geradas pelos testes.
- Novos casos de gravação: todas as câmaras indisponíveis e uma disponível com outra
  indisponível. O segundo caso manteve vídeo e áudio, com uma câmara na fotografia
  da execução, preservando as duas câmaras selecionadas nas definições guardadas.
- Preservação de credencial ao migrar a origem única para a lista de perfis; remoção
  explícita de credenciais e aceitação de palavras-passe vazias verificadas.
- Navegador: Apply antes de aplicar inglês, idioma bilingue fixo, ausência da versão
  no cabeçalho, importação com RecordingsPath, tooltip de caminho e nome de dispositivo,
  alinhamento da opção de fallback (diferença vertical de 0 px), ordenação e limites
  dos triângulos, alternância Local/RTSP e ganho condicionado à origem.
- Navegador: Não no aviso de palavras-passe manteve os dados e a revisão; Sim guardou
  as credenciais vazias. A seleção RTSP persistiu após recarregar.
- Navegador: bloqueio da eliminação de câmara marcada/fonte selecionada, cancelamento
  sem eliminação e confirmação da eliminação de elementos não selecionados.
- Não havia dispositivos locais acessíveis à conta de ensaio; a lista e a seleção
  de hardware local devem ser confirmadas com a conta real do serviço.
- SQL real não foi repetido: o esquema e o transporte SQL não foram alterados.
  Os resultados históricos da base estão em VALIDATION_V10.md.
