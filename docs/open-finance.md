# Open Finance no Zeno

Conexão bancária via Open Finance para importar transações automaticamente. Recurso do plano pago.

## Arquitetura

```
App (Expo)  --JWT do usuário-->  API (ASP.NET)  --sk_live-->  Banco MCP --> Pluggy --> Open Finance
  src/api/openFinance.ts          api/openfinance/*                 (agregador)
  src/lib/openFinance.ts          webhooks/openfinance  <--HMAC--   (avisos)
  src/utils/openFinanceMerge.ts   openfinance/retorno   --302-->    zeno://openfinance/callback
```

- **A chave de API nunca vai ao app.** Ela fica só no servidor.
- **Provedor atrás de interface** (`IOpenFinanceProvider`). Trocar de provedor é outra implementação.
- **Posse da conexão:** o `client_ref` (id do usuário) é gravado na conexão como `custom_label`. A lista do workspace é filtrada por esse valor. Não há tabela de mapeamento para o fluxo básico.
- **Sem plano pago, 402.** O gate é `IOpenFinanceEntitlement`, fechado por padrão (`RequirePaidPlan = true`).

## Fluxo

1. App chama `POST /api/openfinance/connect`. O backend cria a connect session com `client_ref = userId` e `redirect_uri` https.
2. App abre `connect_url` com `expo-web-browser`.
3. Ao terminar, o banco redireciona para `https://<api>/openfinance/retorno?status=connected|error|canceled&cs=...`. A rota repassa para `zeno://openfinance/callback`.
4. Webhook `connection.created` confirma a conexão. App recarrega `GET /api/openfinance/connections`.
5. App chama `POST /api/openfinance/sync` (sem bancos específicos: sincroniza todas as conexões `Connected` do usuário) e mescla pelo `externalId`. Cada banco é lido separadamente: se um falhar, os outros são importados e `failedConnections` informa quantos falharam. Só há erro 502 quando todos falham.

Vários bancos por usuário: cada conexão é um item no workspace com o mesmo `custom_label` (userId). Conectar outro banco cria outra conexão, sem substituir as existentes.

## Endpoints

| Método | Rota | Descrição |
|---|---|---|
| POST | `/api/openfinance/connect` | Cria a connect session. 402 sem plano pago. |
| GET | `/api/openfinance/connections` | Conexões do usuário. |
| DELETE | `/api/openfinance/connections/{id}` | Desconecta. 404 se não for do usuário. |
| POST | `/api/openfinance/sync` | Importa para os lançamentos (`Entry`) as transações efetivadas e as faturas das conexões do usuário. Corpo opcional `{ from, to }`; sem datas, 90 dias. Resposta: `accounts`, `imported`, `skipped`, `failedConnections`. |
| POST | `/webhooks/openfinance` | Webhook assinado (`X-MCP-Signature`). 401 se a assinatura for inválida. |
| GET | `/openfinance/retorno` | Repassa o retorno da connect session para o app. |

## Configuração

| Chave (env) | Padrão | Observação |
|---|---|---|
| `OpenFinance__Provider` | `mock` | `mock` só em `Development`. Produção: `banco-mcp`. |
| `OpenFinance__RequirePaidPlan` | `true` | Em dev local, `false` libera a conexão. |
| `OpenFinance__RedirectUri` | — | Obrigatório com `banco-mcp`. `https://<api>/openfinance/retorno`. |
| `OpenFinance__BancoMcp__ApiKey` | — | Workspace key `sk_live_...`. Use user-secrets em dev. |
| `OpenFinance__BancoMcp__InstallId` | — | `mi_...`, obtido em `GET https://app.mcp.ai/api/mcps`. |
| `OpenFinance__BancoMcp__WebhookSecret` | — | Obrigatório. Sem ele, todo webhook é rejeitado. |
| `OpenFinance__BancoMcp__BaseUrl` | `https://api.mcp.ai/api` | Base da API. |

**Cadastro do webhook** (uma vez, com a workspace key):
`PUT https://api.mcp.ai/api/installs/<mi_...>/webhook` com `url` (https), `events: ["connection.created", "pluggy.inbound"]` e `secret`. O `PUT` substitui a configuração inteira.

## Confirmado pelo suporte (ticket tkt_vo_Hiinus5Zv, 09/12/2026)

- **Uso comercial permitido por escrito** no Enterprise, desde que as conexões passem pelos sistemas do Banco MCP (conexões, connect sessions e API).
- **LGPD:** Zeno é controlador; Banco MCP é operador; Pluggy é suboperadora. Sem DPA separado; vale a Política de Privacidade do Banco MCP.
- **Cobrança por autorização no banco.** Desconectar libera a vaga em minutos. **Conexão com erro ou consentimento vencido continua cobrada** até ser desconectada.
- **Sem sandbox.** Testes são com conta real. Para dev, use o provedor `mock`.
- **Sem SLA.** Relatar problemas: `POST https://api.mcp.ai/api/openfinance/report`.
- **API:** todas as rotas são POST com envelope `{ ok, tool, result }`. Rate limit de 2 req/s com burst de 10, por workspace. 429 traz `retry_after_ms`.
- **Webhook:** `connection.created` e `pluggy.inbound` (sem dados bancários). Assinatura `X-MCP-Signature: t=<ms>,v1=<hmac-sha256(secret, "t.corpo")>`, com janela de 5 minutos. **Não há reentrega.**

## Pendências

**Bloqueantes para liberar o plano pago**

- [ ] **Reconciliação.** Job periódico (ex.: a cada 6h) que recupera conexões perdidas pelo webhook e desconecta as que ficaram mais de 7 dias em erro. Precisa de persistência de "erro desde". Sem isso, conexões em erro continuam sendo cobradas. Não implementado.
- [ ] **Cobrança.** Implementar `IOpenFinanceEntitlement` com a assinatura real.
- [ ] **Confirmar os nomes dos campos de resposta** (contas, transações, conexões) no OpenAPI `https://api.mcp.ai/api/openfinance/_openapi` ou numa resposta real. Os mapeamentos aceitam variações estilo Pluggy. Conferir também o **sinal** do valor das transações. O OpenAPI não pôde ser baixado no ambiente de desenvolvimento (proxy bloqueou `api.mcp.ai`).
- [ ] **Tela de conexão no app.** Ainda não existe.

**Não bloqueantes**

- [ ] **Persistir `externalId`** nos lançamentos para deduplicar entre sessões.
- [ ] **Webhook `pluggy.inbound`** marcar a conexão para sincronizar (ou push silencioso). Hoje só registra no log.
- [ ] **Avisar o usuário** quando a conexão entrar em erro.
- [ ] **Testes do adaptador:** assinatura HMAC, 429 e paginação, com `HttpMessageHandler` falso.

## Testes

- `Zeno.Tests/OpenFinanceServiceTests.cs`: gate de plano, posse da conexão e agregação do sync (provedor mockado).
- Provedor `mock` para testar o fluxo inteiro em `Development`.
