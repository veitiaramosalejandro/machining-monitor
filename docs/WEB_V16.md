# MachiningMonitor v16 — arranque sem máquinas e eliminação

Pacote completo baseado na v15 completa. Referência PowerShell v319 e contratos HTTP v6 mantidos.

## Primeira utilização sem máquinas

Não é necessário criar uma máquina fictícia nem definir uma chave de Driver inicial. Basta ter um cliente administrativo com `CanConfigureRecording: true` e `MachineIds: []`.

Exemplo da secção Security do ficheiro persistente `C:\ProgramData\MachiningMonitor\appsettings.Local.json`:

```json
{
  "Security": {
    "Clients": [
      {
        "Name": "recording-administration",
        "KeySha256": "SUBSTITUIR_PELO_HASH_SHA256_DA_CHAVE_ADMINISTRATIVA",
        "MachineIds": [],
        "QualitySources": [],
        "CanConfigureRecording": true
      }
    ]
  }
}
```

O exemplo não contém uma chave real. Gerar a chave administrativa e o respetivo hash com `scripts/New-ApiKey.ps1`, ou conservar os dados do administrador já existente. O hash administrativo continua necessário para autenticar essa chave e permitir a recuperação do acesso. Não é um hash de Driver ou de uma máquina.

Na primeira migração a partir de User Secrets, o serviço conserva as máquinas que aí estiverem definidas. Uma configuração antiga com CNC-01 não é apagada automaticamente. Para uma instalação totalmente nova, definir apenas o administrador sem máquinas; para uma instalação existente, utilizar a eliminação pela página.

Sem máquinas, a página apresenta uma indicação para começar por **Adicionar máquina**. As definições do acesso administrativo continuam disponíveis, enquanto os controlos dependentes da máquina ficam desativados. As chaves dos Drivers só são criadas quando as máquinas são adicionadas; o serviço calcula e guarda os hashes automaticamente e conserva uma cópia cifrada da chave para consulta posterior.

## Eliminar uma máquina

Selecionar a máquina e escolher **Eliminar máquina**. A confirmação explica que o Driver deixará de poder enviar pedidos para essa máquina e que as gravações e os dados existentes serão preservados.

- Só o administrador autorizado pode eliminar a máquina; uma chave de Driver não tem essa permissão.
- Uma máquina com gravação em arranque, em curso ou em finalização não pode ser eliminada. Terminar primeiro a execução.
- A eliminação de uma máquina criada pela página remove a sua chave gerida.
- Uma máquina herdada de `Security:Clients:MachineIds` também pode ser eliminada. O serviço persiste a revogação do seu âmbito para que não reapareça após reiniciar, mesmo que a referência antiga permaneça no ficheiro de segurança.
- A reserva de arranque e a eliminação são coordenadas para que um início já em fila não lance uma gravação de uma máquina entretanto eliminada.
- Os ficheiros de gravação, o histórico e as definições guardadas não são apagados. A gravação automática é desativada.

Eliminar a última máquina não elimina o acesso de administração. É possível continuar ligado, definir o utilizador/palavra-passe, reiniciar o serviço e adicionar novas máquinas.

## Máquina inicial cuja chave não podia ser consultada

Selecionar essa máquina, eliminá-la e voltar a adicioná-la pela página, usando o mesmo identificador se necessário. A nova criação gera uma chave exclusiva, cifrada e consultável através de **Chave do Driver**. Copiar a chave para o Driver e rever as definições antes de voltar a ativar a gravação automática.

A recriação não reautoriza as chaves antigas do ficheiro de segurança. As definições anteriores podem ser conservadas para o mesmo identificador, mas a gravação começa desativada. O histórico anterior continua preservado.

## Atualizar

Parar o serviço anterior, sobrepor a solução completa, compilar e reiniciar. A pasta ProgramData não é substituída pelo pacote. Preservar `web-administration.json` e `data\keys`.

## Validação

- Compilação sem avisos nem erros e sintaxe JavaScript validada.
- 72 verificações HTTP de administração: arranque com zero máquinas, primeira criação, eliminação de máquinas herdadas e geridas, confirmação, bloqueio durante gravação, persistência após reinício, preservação do histórico e revogação das permissões antigas mesmo após recriação.
- 76 verificações de gravação/configuração, incluindo RTSP/FFmpeg real, e 217 verificações gerais. Integração SQL não repetida; esquema mantido.
- Navegador: acesso administrativo sem máquinas, indicação inicial, controlos desativados e abertura/cancelamento do formulário da primeira máquina verificados.
- A eliminação efetiva e a criação efetiva foram verificadas nos testes HTTP isolados; não foram efetuadas sobre a instalação real do utilizador.
