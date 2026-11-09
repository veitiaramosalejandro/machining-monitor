# Criar o esquema MachiningMonitor

Pressuposto: a base de dados MachiningMonitor já existe e não contém tabelas.
A criação é feita por um único ficheiro:

`database/001_CreateMachiningMonitor.sql`

## Executar no SQL Server Management Studio

1. Parar o MachiningMonitor enquanto prepara a base de dados.
2. Abrir o ficheiro 001_CreateMachiningMonitor.sql desta entrega.
3. Selecionar a base MachiningMonitor na ligação/janela de consulta.
4. Executar o ficheiro completo uma vez.
5. Atualizar e iniciar o serviço com a ligação SQL e os clientes configurados.

O script cria diretamente o esquema final, sem passar por tabelas incompletas ou
aplicar ALTER TABLE intermédios. Inclui:

- O esquema ma.
- ma.Messages, com metadados comuns e o JSON original.
- ma.Contexts, com todos os campos específicos do contexto.
- ma.Events, com todos os campos específicos do evento.
- Chaves, relacionamentos e índices.
- ma.ContextDetails e ma.EventDetails, para consulta do contrato completo.
- dbo.__EFMigrationsHistory, preenchido para corresponder à versão atual do serviço.

```sql
SELECT * FROM ma.ContextDetails;
SELECT * FROM ma.EventDetails;
```

A criação decorre numa transação. O script exige uma base sem tabelas e recusa
uma base já preenchida antes de a modificar. Não cria nem elimina a base de dados.
Para uma primeira utilização SQL nao e necessario executar os scripts de conversao de identidades antigas.

As migrações EF permanecem internamente no projeto para evolução futura do esquema.
Depois de executar este script, o histórico indica que o serviço está atualizado;
não é necessário executar --initialize-database para completar a criação.

Os contratos continuam na v6 e as API keys existentes mantêm-se. Os dados comuns
(máquina, sessão, sequência, execução e tempo) ficam em ma.Messages e aparecem
nas vistas completas. Os enumeráveis são inteiros nas colunas SQL e nomes no JSON.
