# Validação do MachiningMonitor

Entrega v12: [WEB_V12.md](WEB_V12.md).

Validação da interface v11: [WEB_V11.md](WEB_V11.md).

Resultados atuais da v10: [VALIDATION_V10.md](VALIDATION_V10.md).
Os resultados da v9 abaixo mantêm-se como referência da base completa.

## Executar as verificações

MachiningMonitor.Checks é um executável de verificação; não é executado por dotnet test.
Na raiz da solução:

```powershell
dotnet restore
dotnet build -m:1
dotnet run --project tests/MachiningMonitor.Checks --no-build
```

Sem ligação SQL, executa os testes de contratos, mapeamento, fila e HTTP e assinala
os testes SQL como SKIPPED. Para executar o conjunto completo numa instância de
desenvolvimento com permissão de criar/remover bases temporárias:

```powershell
$env:MACHININGMONITOR_TEST_SQL = 'Server=SERVIDOR\INSTANCIA;Integrated Security=True;Encrypt=True;Connect Timeout=5'
dotnet run --project tests/MachiningMonitor.Checks --no-build
```

O programa substitui Initial Catalog por MachiningMonitor_Test_<GUID> e usa uma
segunda base com sufixo _Fresh para o script completo. Remove apenas essas bases,
com verificação dos nomes gerados. Não usar credenciais de produção. Num servidor
local de teste sem certificado configurado, pode acrescentar TrustServerCertificate=True.
A configuração publicada mantém validação do certificado.

Os testes iniciam o serviço em HTTP/Development numa porta local temporária e
terminam os processos no final. Os artefactos de teste ficam numa pasta temporária
identificada em caso de erro. Uma interrupção deliberada verifica a recuperação
após término do processo.

## Resultado desta entrega

- Compilação dos quatro projetos sem erros nem avisos.
- 727 verificações aprovadas, incluindo SQL Server real em bases temporárias isoladas.
- 29 módulos C# com cabeçalho e 65 métodos/construtores/funções locais documentados.
- Comentários do código em inglês; intervalo antes de comentários acima do código
  e entre métodos; comentários laterais não exigem esse intervalo.
- Ficheiros de texto da entrega uniformizados para CRLF.

## Cobertura

Contratos: campos da MA v315 comparados com o inventário original de 27 campos,
valores ajustados sem percentagem, grandezas medidas, stock, incrementos, tempo
de uso, dentes, limites, campos opcionais, enumerações e classificações manuais/IA.

Continuidade: reenvios concorrentes, capacidade da fila, conflitos de ID e sequência,
reinícios, reconhecimento de mensagens antigas após acrescentar campos opcionais,
autenticação e autorização por máquina/origem, pedidos inválidos, OpenAPI e consola.

SQL: todos os campos específicos têm colunas mapeadas. O script único foi executado numa base vazia e verificado quanto a tabelas, índices, vistas e histórico completo. A repetição numa base com tabelas é recusada sem alterar os dados. As migrações internas EF também foram testadas com dados antigos, incluindo textos longos e valores anteriores. As transações e a entrega após reinício/reconexão continuam verificadas.

Os dados preexistentes nas bases do utilizador não foram alterados.

## Verificações no destino

Não foi instalado um serviço Windows permanente, nem executado o serviço em Linux.
Validar no destino a conta de execução, certificado HTTPS, permissões SQL, pasta
persistente e reinício do sistema operativo. A integração CNC real e a gravação
RTSP continuam fora desta etapa. A atualização SQL está descrita em SQL_SETUP.md.
