# Open Finance no Zeno

Conexão bancária via Open Finance para importar transações automaticamente. Recurso do plano pago.

## Arquitetura

```
App (Expo)  --JWT do usuário-->  API (ASP.NET)  --chave de API-->  Banco MCP --> Pluggy --> Open Finance
  src/api/openFinance.ts          api/openfinance/*                  (provedor)
  src/lib/openFinance.ts          Zeno.Application/OpenFinance
  src/utils/openFinanceMerge.ts   Zeno/Services/OpenFinance
```

- **A chave de API nunca vai ao app.** Ela fica só no servidor.
- **Provedor atrás de interface** (`IOpenFinanceProvider`). Trocar de provedor é escrever outra implementação e mudar `OpenFinance:Provider`.
- **Posse da conexão** é checada pelo próprio provedor (`client_ref` = id do usuário). Não há tabela local de conexões.
- **Sem plano pago, 402.** O gate é `IOpenFinanceEntitlement`. Hoje ele é fechado por padrão (`RequirePaidPlan = true`), porque o backend ainda não tem cobrança.

## Endpoints

| Método | Rota | Descrição |
|---|---|---|
| POST | `/api/openfinance/connect` | Gera a URL de autorização do banco. 402 sem plano pago. |
| GET | `/api/openfinance/connections` | Lista as conexões do usuário. |
| DELETE | `/api/openfinance/connections/{id}` | Desconecta. 404 se a conexão não for do usuário. |
| GET | `/api/openfinance/connections/{id}/sync?from=yyyy-MM-dd` | Contas e transações desde `from`. Sem `from`, usa 90 dias. |
| POST | `/webhooks/openfinance/{segredo}` | Aviso de movimentação nova. Sem JWT; protegido pelo segredo na URL. |

Fluxo do app: `connect` → abre a URL com `expo-web-browser` → volta por `zeno://openfinance/callback` → `sync` com `from = lastSyncAt − 3 dias` (pega transações que chegam atrasadas) → mescla pelo `externalId`.

## Configuração

| Chave (env) | Padrão | Observação |
|---|---|---|
| `OpenFinance__Provider` | `mock` | `mock` só é aceito em `Development`. Use `banco-mcp` em produção. |
| `OpenFinance__RequirePaidPlan` | `true` | Em dev local, `false` libera a conexão para testes. |
| `OpenFinance__WebhookPathSecret` | — | Obrigatório para o webhook responder. Gere um valor longo e aleatório. |
| `OpenFinance__BancoMcp__ApiKey` | — | Obrigatório com `banco-mcp`. Use user-secrets em dev. |
| `OpenFinance__BancoMcp__BaseUrl` | `https://api.mcp.ai/banco` | **Não confirmado.** Ver pendências. |

No app: `EXPO_PUBLIC_API_URL` já aponta para a API.

## Pendências antes de produção

**Bloqueantes**

- [ ] **Uso comercial por escrito.** Os termos do Banco MCP proíbem "revenda indevida de acesso" e não tratam de app de terceiros. Sem confirmação, não ligar em produção.
- [ ] **Documentação REST.** Só `GET /v1/openfinance/accounts` é pública. Confirmar os caminhos marcados com `TODO(confirmar)` em `BancoMcpProvider.cs`: connect session, conexões, transações, cancelamento, nomes de parâmetros e campos.
- [ ] **Papéis na LGPD** (controlador/operador) e DPA.
- [ ] **Cobrança.** Implementar `IOpenFinanceEntitlement` com a assinatura real.

**Não bloqueantes**

- [ ] **Modelo de lançamentos.** Persistir `externalId` (e a origem `banco`/`manual`) nos lançamentos para a mesclagem funcionar entre sessões. Hoje o app só recebe as transações.
- [ ] **Webhook.** Marcar a conexão como "suja" (ou enviar push silencioso) em vez de só registrar o aviso. Exige persistência.
- [ ] **Assinatura do webhook.** Confirmar se existe HMAC; hoje a proteção é só o segredo na URL.
- [ ] **Tela do app.** Ainda não há UI para conectar, listar e desconectar bancos.
- [ ] **Testes do adaptador.** Cobrir paginação, 429 e mapeamentos com um `HttpMessageHandler` falso.

## Testes

- `Zeno.Tests/OpenFinanceServiceTests.cs`: gate de plano, posse da conexão e agregação do sync (com provedor mockado).
- Provedor `mock` para testar o fluxo inteiro sem custo, em `Development`.
