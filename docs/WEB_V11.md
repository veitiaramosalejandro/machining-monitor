# Página web — v11

Entrega completa baseada no pacote integral da v10, preservando a referência MA v319.

## Alterações

- Escolha de idioma no topo, disponível antes e depois da entrada: Português / English.
- O botão Aplicar idioma traduz imediatamente a página, mensagens, estados, títulos,
  campos e botões, sem navegar nem perder valores em edição.
- A escolha é mantida no navegador. Escolher outra opção sem clicar em Aplicar não
  muda a página. Aplicar o idioma não guarda automaticamente a configuração da máquina.
- Os controlos com título ficam alinhados pela base nas barras com botões.
- Nas tabelas, os campos e botões Usar / Remover ficam centrados verticalmente.
- Revisão N passa a Versão da configuração N, com explicação ao passar o rato.
  É a versão das definições guardadas dessa máquina e permite detetar alterações
  concorrentes. Não é a versão do serviço nem a quantidade de gravações de áudio/vídeo.

## Atualização

Substituir o código pela pasta completa, compilar e voltar a iniciar o serviço.
O UserSecretsId, os ficheiros de dados, as chaves Data Protection e os contratos
mantêm compatibilidade com a v10. Não alterar nem recriar a base SQL para esta atualização.
Os User Secrets ficam fora da pasta e mantêm-se. Preservar appsettings.Local.json
caso exista e manter Ingestion:DataDirectory numa pasta persistente externa.

## Verificação desta entrega

- Compilação da solução e do serviço sem erros nem avisos.
- 217 verificações existentes e 20 verificações de configuração/argumentos passaram.
- JavaScript validado sintaticamente com Node.
- Navegador real: PT → EN → PT, incluindo opções de seleção, mensagens e versão da
  configuração; dados de fonte e volume em edição preservados; idioma mantido após reload.
- Medição dos centros verticais no navegador: diferença de 0 px na barra Máquina /
  Recarregar e nas linhas de fontes entre campos e botões Usar / Remover.
- SQL e captura RTSP não foram repetidos nesta alteração de interface. Os resultados
  da base v10 estão em VALIDATION_V10.md e permanecem documentados como tais.
- A compilação usou os pacotes já disponíveis localmente; a consulta online de
  vulnerabilidades NuGet estava indisponível. Não foram alteradas dependências.
