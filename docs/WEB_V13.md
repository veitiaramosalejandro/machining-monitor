# MachiningMonitor v13 — áudio, largura da página e configuração persistente

Pacote completo baseado na v12 completa. Referência PowerShell: v319, sem alterações.

## Áudio e página

- Volume de gravação (%) à direita do dispositivo de áudio, num campo de 160 px.
- Áudio local: aplica apenas o volume. O antigo LocalAudioGainDb permanece no formato de configuração para compatibilidade, mas é ignorado na gravação.
- RTSP: mantém o ganho individual de cada fonte na tabela e combina-o com o volume de gravação. Exemplo: 50% e +6,02 dB dão aproximadamente o nível original.
- A página ocupa a largura disponível. Nomes e endereços RTSP têm mais espaço. Os botões Remover e Limpar palavra-passe ficam lado a lado, sem sobreposição. Em janelas estreitas, as tabelas permitem deslocamento horizontal.
- O aviso de palavras-passe em branco utiliza «fonte(s)».

## Configuração fora da solução

Destino normal no Windows:

```text
C:\ProgramData\MachiningMonitor\
  appsettings.Local.json       configuração do serviço, SQL, Security e Recording
  data\recording-config\      definições das máquinas, câmaras e áudio
  data\keys\                  chaves que protegem as palavras-passe das fontes
  data\inbox.db                fila de mensagens do Driver
  data\recordings.db           registo de execuções e gravações
  recordings\                 destino de gravações quando a pasta é relativa
```

Os appsettings.json distribuídos na solução são valores de base. As definições específicas da instalação ficam na pasta acima. O ZIP não contém as configurações reais da instalação.

### Primeira atualização para a v13

1. Parar o serviço anterior e a execução de depuração do Visual Studio.
2. Guardar uma cópia de segurança do diretório de dados anterior, incluindo keys, e manter os User Secrets atuais disponíveis.
3. Sobrepor a solução com este pacote completo, compilar e iniciar com a mesma conta Windows e no mesmo ambiente que usava anteriormente. Se estava a usar User Secrets, a primeira execução tem de ser em Development.
4. No primeiro arranque, quando ainda não existe o ficheiro externo, o serviço copia as definições efetivas das secções ConnectionStrings, Security, Recording, Ingestion, Kestrel e Logging. Também preserva AllowedHosts e Urls. Copia o diretório de dados anterior para data, incluindo as chaves e os ficheiros SQLite. Os originais são conservados.
5. Confirmar a criação de C:\ProgramData\MachiningMonitor\appsettings.Local.json e verificar as máquinas na página /recording.

A pasta nova é criada com acesso à conta que a cria, SYSTEM e Administradores. Essa conta precisa de permissão para criar a pasta em ProgramData; quando necessário, fazer o primeiro arranque com privilégios de administrador. Se a pasta já existir, as permissões existentes são conservadas. Ao mudar a conta do serviço, é necessário tratar as permissões e a proteção DPAPI das chaves antes da mudança.

Se o serviço antigo ainda tiver a fila aberta, a migração falha em vez de copiar dados em utilização. A migração também recusa ligações de diretórios e destinos contidos na pasta de origem. Nesses casos, preservar os dados e corrigir a localização antes de repetir o arranque.

### Atualizações seguintes

Depois da primeira migração, o serviço lê a configuração externa. Alterações posteriores em User Secrets ou no appsettings.Local.json da solução deixam de ser utilizadas. Para alterar Recording, Security ou SQL, editar o ficheiro externo e reiniciar. As definições das máquinas continuam a ser alteradas na página web.

Pode sobrepor a pasta da solução: o pacote não sobrepõe ProgramData. Não apagar nem substituir a pasta data\keys isoladamente, porque é necessária para ler as palavras-passe já guardadas.

Variáveis de ambiente continuam a ter prioridade explícita. Uma variável antiga Ingestion__DataDirectory mantém o destino que ela indicar; removê-la para usar o destino normal em ProgramData. MACHININGMONITOR_HOME permite selecionar outra raiz persistente, por exemplo nos testes. Caminhos absolutos de gravações continuam a apontar para o destino escolhido. Caminhos relativos passam a ser resolvidos a partir da raiz persistente; gravações antigas fora de data não são movidas automaticamente.

## Validação

- Solução compilada sem avisos nem erros.
- Testes com RTSP/FFmpeg real: início/fim, vários modos, câmaras, falhas, concorrência e compatibilidade v319.
- Testes de persistência: cópia de dados e chaves, preservação após substituição da solução e leitura de palavras-passe cifradas após migração.
- Página verificada no navegador a 1920, 1280 e 680 px, incluindo volume, ausência do ganho local, aviso e gravação da configuração.
- Integração SQL não repetida nesta versão; contratos e esquema SQL mantêm-se.
