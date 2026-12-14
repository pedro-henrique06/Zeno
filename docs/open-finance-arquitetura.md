# Open Finance no Zeno: arquitetura completa

Documento de desenho. Complementa `docs/open-finance.md` (estado atual do código e endpoints). Aqui ficam o modelo de dados, os fluxos, a cobrança, a segurança e a ordem de implementação.

## 1. Premissas

| Premissa | Fonte | Status |
|---|---|---|
| Zeno é a conta contratante do Enterprise e paga o Banco MCP (R$199,90/mês, 10 conexões incluídas, R$9,90 por conexão extra) | Página de planos do Banco MCP | Preço confirmado. "10 por ciclo" ainda precisa de definição: ativas ao mesmo tempo ou novas por mês |
| Uso comercial permitido por escrito, desde que as conexões passem pelos sistemas do Banco MCP | Ticket tkt_vo_Hiinus5Zv (09/12/2026) | Confirmado |
| LGPD: Zeno é controlador, Banco MCP é operador, Pluggy é suboperadora | Suporte | Confirmado |
| Conexão com erro ou consentimento vencido continua cobrada até ser desconectada | Suporte | Confirmado |
| Sem reentrega de webhook | Suporte | Confirmado. Exige reconciliação |
| Sem sandbox | Suporte | Confirmado. Testes com conta real; dev usa o provedor `mock` |
| `client_ref` devolvido em `connection.created` e `custom_label` na listagem identificam o usuário | Documentação parcial | **Não validado com conta real.** É o maior risco do desenho |
| Nomes e sinal dos campos de resposta (contas, transações) | OpenAPI sem schemas de resposta | **Não validado** |
| XP suportada pelo Banco MCP | Não verificado | **Pendente** |

Os itens com **Não validado** são cobertos pela Fase 0 (seção 11).

## 2. Visão de componentes

```mermaid
flowchart LR
  subgraph Cliente
    APP["App Expo (iOS)"]
  end

  subgraph Zeno["API Zeno (ASP.NET, Railway)"]
    CTRL["Controllers\n(JWT do usuário)"]
    WH["Receptor de webhook\n(HMAC, anônimo)"]
    RET["Retorno\n302 para zeno://"]
    SVC["OpenFinanceService\n(regras de negócio)"]
    PROV["IOpenFinanceProvider\nBancoMcpProvider / Mock"]
    ENT["IOpenFinanceEntitlement\nplano pago"]
    SYNC["Fila de sync\n(throttle 2 req/s)"]
    JOB["Job de reconciliação\n(a cada 6h)"]
    PUSH["Push Expo\n(alertas)"]
    BILL["Receptor de cobrança\nApple S2S / Stripe"]
  end

  subgraph Dados["MongoDB"]
    C1[(openfinanceconnections)]
    C2[(openfinancesessions)]
    C3[(entries)]
    C4[(subscriptions)]
    C5[(webhook_events)]
  end

  subgraph Externo
    BM["Banco MCP\napi.mcp.ai"]
    CP["Páginas de conexão\napp.mcp.ai"]
    PL["Pluggy"]
    BANK["Bancos (Open Finance)"]
    STORE["Apple App Store\nou Stripe"]
  end

  APP -->|"JWT"| CTRL
  APP -->|"abre no navegador"| CP
  CTRL --> SVC
  SVC --> PROV
  SVC --> ENT
  SVC --> SYNC
  SVC --> C1
  SVC --> C2
  SVC --> C3
  ENT --> C4
  PROV -->|"sk_live (só no servidor)"| BM
  BM --> PL --> BANK
  BM -->|"webhooks assinados"| WH
  WH --> C5
  WH --> SVC
  CP -->|"redirect"| RET
  RET --> APP
  JOB --> SVC
  SVC --> PUSH
  STORE -->|"notificações"| BILL
  BILL --> C4
```

Pontos de desenho:

- **Única saída para o Banco MCP é o backend.** O app nunca recebe a `sk_live`.
- **Cobrança fica atrás de `IOpenFinanceEntitlement`.** A implementação muda conforme a decisão Apple IAP ou Stripe, sem mexer no fluxo de conexão.
- **O banco de dados do Zeno é a fonte de verdade para o app.** O app lê do Zeno, não do Banco MCP. Isso reduz chamadas e custo.

## 3. Modelo de dados

### 3.1 `openfinanceconnections`

Uma linha por autorização bancária (uma conexão cobrada pelo Banco MCP).

| Campo | Tipo | Observação |
|---|---|---|
| `_id` | string | `connection_id` do Banco MCP. Chave natural. |
| `userId` | Guid | Dono no Zeno. Preenchido só depois de validar a posse. |
| `clientRef` | string | Valor enviado na connect session (id do usuário). |
| `institutionName` | string | Nome do banco, para a tela. |
| `status` | enum | `Pending`, `Connected`, `Error`, `Disconnected`, `DisconnectPending` |
| `createdAt` | date | |
| `linkedAt` | date | Quando o webhook confirmou a posse. |
| `lastSyncAt` | date | Último sync bem-sucedido. |
| `dirtyAt` | date | Marcada por `pluggy.inbound`. Indica sync pendente. |
| `errorSince` | date | Preenchido uma vez ao entrar em erro. Usado pelo prazo de 7 dias. |
| `disconnectedAt` | date | |
| `providerStatus` | string | Último status cru do provedor, para diagnóstico. |

Índices: `_id` (único, nativo), `userId` + `status`, `status` + `errorSince`.

Regra: `DisconnectPending` existe para o caso em que a chamada de desconexão falhou. A conexão continua cobrada, então o job tenta de novo até dar certo.

### 3.2 `openfinancesessions`

Uma linha por connect session emitida. Serve para validar que um `connection.created` corresponde a algo que o Zeno realmente iniciou.

| Campo | Tipo |
|---|---|
| `_id` | string (`session.id`) |
| `userId` | Guid |
| `createdAt`, `expiresAt` | date |
| `consumedAt` | date, preenchido quando o webhook vincula a conexão |

Índices: `userId` + `consumedAt`. Sessões expiradas são removidas por TTL.

### 3.3 `entries` (lançamentos importados)

Decisão: os lançamentos importados são `Entry`, a mesma coleção dos lançamentos manuais. Assim o app não precisa mesclar duas fontes, e o código de sync e de faturas do cartão do `master` é reaproveitado.

- `externalId` (campo que já existe em `Entry`): `tx:<id>` para transações e `bill:<id>` para faturas. Índice único parcial em (`userId`, `externalId`) onde `externalId` existe. É isso que impede duplicatas.
- Transações entram só quando efetivadas (POSTED). Pagamentos de fatura (`PAGAMENTO DE FATURA`) são ignorados, porque as compras já entram pela fatura do cartão.
- Lançamentos manuais nunca são alterados pelo sync.
- A deduplicação automática por valor e data, entre lançamentos manuais e importados, fica fora desta fase.

### 3.4 `webhook_events`

Registro de cada evento recebido, com `eventKey` derivado do corpo e do `t` da assinatura.

- Descarta duplicatas dentro da janela de 5 minutos.
- Guarda o tipo, o recebimento e o resultado do processamento, sem o corpo bruto completo, para respeitar a minimização da LGPD.
- Retenção: 30 dias.

### 3.5 `subscriptions`

Entitlement do plano pago, independente do provedor de cobrança.

| Campo | Tipo |
|---|---|
| `userId` | Guid |
| `provider` | `apple` ou `stripe` |
| `externalId` | `originalTransactionId` (Apple) ou id da assinatura (Stripe) |
| `productId` | |
| `status` | `active`, `grace`, `expired`, `revoked` |
| `expiresAt` | date |
| `lastEventAt` | date. Usado para ignorar notificações antigas. |

Índice único: (`provider`, `externalId`). `IOpenFinanceEntitlement.HasAccessAsync` lê essa coleção.

## 4. Fluxos

### 4.1 Conectar um banco

```mermaid
sequenceDiagram
  participant U as Usuário
  participant A as App
  participant Z as API Zeno
  participant B as Banco MCP
  participant K as Banco (Open Finance)

  U->>A: Toca em "Conectar banco"
  A->>A: Mostra consentimento (quem processa os dados)
  A->>Z: POST /api/openfinance/connect (JWT)
  Z->>Z: Confere plano pago e limite de conexões do usuário
  Z->>B: POST /api/connect-sessions (client_ref = userId, redirect_uri https)
  B-->>Z: session.id e connect_url
  Z->>Z: Grava openfinancesessions (pendente)
  Z-->>A: connect_url
  A->>B: Abre connect_url no navegador
  U->>B: Escolhe o banco e autoriza
  B->>K: Consentimento Open Finance
  B-->>Z: webhook connection.created (assinado)
  Z->>Z: Valida assinatura, sessão pendente e client_ref
  Z->>Z: Grava conexão como Connected e consome a sessão
  B-->>Z: redirect para /openfinance/retorno
  Z-->>A: 302 para zeno://openfinance/callback
  A->>Z: GET /api/openfinance/connections
  A->>Z: GET /api/openfinance/connections/{id}/sync
```

Regras:

- O webhook pode chegar antes ou depois do redirect. Por isso o app não decide o estado pelo redirect: ele só recarrega do Zeno.
- Se o `client_ref` do webhook não bater com uma sessão pendente, a conexão **não** é vinculada. Ela vai para a fila de órfãs (4.5).
- Limite por usuário: 2 conexões ativas por padrão, configurável. Isso protege o custo do Enterprise. O valor final é uma decisão de produto.

### 4.2 Recebimento de webhook

1. Ler o corpo bruto. Validar `X-MCP-Signature` com HMAC-SHA256 e tolerância de 5 minutos. Sem assinatura válida, responder 401 e não processar.
2. Checar `webhook_events`. Duplicata: responder 200 sem reprocessar.
3. Tratar por tipo:
   - `connection.created`: vincular (4.1).
   - `pluggy.inbound` com `item/updated` ou `transactions/*`: marcar `dirtyAt` e enfileirar sync.
   - `pluggy.inbound` com `item/error`: `status = Error`, `errorSince` (só se estiver vazio), push para o usuário.
   - Evento de recuperação: `status = Connected`, limpar `errorSince`.
4. Responder 200 em até 2 segundos. O trabalho pesado vai para a fila.

### 4.3 Sincronização

Disparos: abrir o app, puxar para atualizar, `dirtyAt` preenchido, job periódico para conexões com `dirtyAt` antigo.

1. Janela: `from = lastSyncAt − 3 dias` (ou 90 dias na primeira vez). A sobreposição cobre lançamentos que chegam com atraso.
2. Chamar `transactions/list` com `page_size = 500`, paginando até o fim.
3. Para cada lançamento: normalizar o sinal do valor, mapear o tipo (PIX, débito, crédito, transferência, outro) e fazer upsert por (`userId`, `externalId`).
4. Atualizar `lastSyncAt` e limpar `dirtyAt` só ao final com sucesso. Falha parcial não avança o cursor.
5. Todas as chamadas passam pela fila de throttle, de no máximo 2 req/s com burst de 10, por workspace. Um 429 respeita `retry_after_ms`.
6. Um sync por conexão de cada vez. Conexões diferentes podem sincronizar em sequência, nunca em paralelo.

### 4.4 Desconectar

1. O usuário pede para remover o banco, ou a conta é excluída (4.7).
2. Marcar `DisconnectPending`.
3. Chamar `DELETE` no Banco MCP.
4. Sucesso: `Disconnected` com `disconnectedAt`. Os lançamentos importados permanecem, salvo se for exclusão de conta.
5. Falha: a conexão continua `DisconnectPending`. O job de reconciliação tenta de novo. Enquanto estiver pendente, a conexão ainda é cobrada, então o alerta de falha vai para o ops.

### 4.5 Reconciliação (job a cada 6 horas)

O webhook não tem reentrega, então o job é a rede de segurança.

1. Listar todas as conexões do workspace (`connections/list`).
2. Para cada conexão remota:
   - Existe localmente: atualizar `providerStatus`. Se o status remoto for erro e o local não, preencher `errorSince`. Se estiver ok, limpar.
   - Não existe localmente e o `client_ref` corresponde a um usuário com sessão pendente ou válida: vincular.
   - Não existe localmente e não dá para vincular: **órfã**. Ela continua cobrada. Registrar e alertar o ops. A política de ação fica em aberto (seção 10).
3. Para cada conexão local que não aparece no remoto: marcar `Disconnected` (provavelmente foi removida no painel do Banco MCP).
4. Conexões em `Error` com `errorSince` há mais de 7 dias: chamar `DELETE` e marcar `Disconnected`. O usuário é avisado antes, pelo push.
5. Conexões em `DisconnectPending`: tentar `DELETE` de novo.
6. Relatório do job: contagens por ação, para acompanhar custo e saúde.

### 4.6 Assinatura do plano

Depende da decisão de cobrança (seção 10). Os dois caminhos convergem para o mesmo `subscriptions` e para `IOpenFinanceEntitlement`.

- **Apple In-App Purchase (com RevenueCat ou direto):** o app compra pelo StoreKit. O backend valida a transação com a App Store Server API e recebe as notificações server-to-server. Obrigatório para assinatura digital vendida dentro do app iOS (diretriz 3.1.1).
- **Stripe:** Checkout e Billing fora do app, ou seja, pela web. Os eventos do Stripe atualizam `subscriptions`. Usar só se a venda não acontecer dentro do app. A regra da Apple restringe isso, então exige checagem antes.

Efeito da inadimplência ou do cancelamento: sem plano ativo, o usuário não cria conexões novas. Conexões existentes têm período de carência. Ao fim da carência, o sistema desconecta, para parar a cobrança do Enterprise. O prazo da carência é decisão de produto.

### 4.7 Exclusão de conta (LGPD)

1. `AccountDeletionService` chama `OpenFinanceService.DeleteAllForUserAsync`.
2. Para cada conexão do usuário, executar 4.4.
3. Apagar lançamentos `openfinance` do usuário, sessões e conexões locais.
4. Manter um registro mínimo (userId com hash, data, quantidade de conexões desconectadas) para prova de cumprimento.

Se algum `DELETE` falhar, a conta ainda é apagada. As conexões ficam como `DisconnectPending` sem usuário, e o job conclui a desconexão. Isso evita que a cobrança continue por causa de uma falha de rede.

## 5. Segurança e privacidade

- **Chave no servidor.** `sk_live` só nas variáveis do Railway, nunca em log, nunca no app e nunca no repositório. Logs mostram no máximo os últimos 4 caracteres.
- **Autorização por usuário.** Toda rota de usuário pega o `userId` do JWT. Acesso a conexão de outro usuário responde 404, não 403, para não revelar existência.
- **Webhook.** Rota anônima, mas só processa o que tem assinatura válida e timestamp dentro de 5 minutos. Sem `WebhookSecret`, rejeita tudo.
- **Retorno do navegador.** Só repassa `status` e `cs` para o deep link. Não confia no redirect para decidir estado.
- **Minimização de logs.** Não registrar descrição, valor ou conta de lançamento. Registrar ids e contagens.
- **Criptografia em repouso.** Descrições e valores de lançamento podem usar os serializadores criptografados que já existem no projeto. Decidir na Fase 1.
- **Consentimento.** Tela antes da conexão dizendo quem processa os dados (Zeno, Banco MCP, Pluggy) e como revogar. Atualizar a Política de Privacidade do Zeno.
- **Direitos do titular.** Exportação e exclusão são atendidas pelos fluxos 4.4 e 4.7.
- **App Store.** Preparar as notas de revisão explicando o uso de Open Finance e o caminho de desconexão.

## 6. Falhas e resiliência

| Falha | Comportamento |
|---|---|
| Webhook perdido | Reconciliação (4.5) recupera em até 6 horas |
| Banco MCP fora do ar | Rotas respondem 502. Sync tenta de novo com backoff. Sem nova cobrança, porque nada foi criado |
| 429 | Espera `retry_after_ms` e reenfileira |
| 402 `insufficient_credits` | Bloqueia novas conexões e alerta o ops com prioridade alta |
| Sessão de conexão expira | Sessão marcada como expirada. Usuário inicia de novo |
| Lançamento duplicado | Índice único (`userId`, `externalId`) impede a duplicação |
| Erro de conexão no banco | `Error` + push. Prazo de 7 dias antes da desconexão automática |
| Desconexão falha | `DisconnectPending` até o job conseguir |

## 7. Observabilidade

Métricas (Railway logs e um painel simples):

- Conexões ativas e total de conexões cobradas.
- Conexões em `Error` e idade de `errorSince`.
- Órfãs detectadas pela reconciliação.
- Duração e falhas de sync.
- Contagem de 429 e 402.
- Webhooks rejeitados por assinatura inválida.

Alertas para o ops: 402, órfãs acima de zero, `DisconnectPending` acima de um limite, falha de desconexão na exclusão de conta.

## 8. Ambientes

| Ambiente | Provedor | Credencial | Observação |
|---|---|---|---|
| Dev local | `mock` | Nenhuma | `Development` obrigatório |
| Staging | `banco-mcp` | Workspace key de teste | Conta bancária real própria. Sem sandbox |
| Produção | `banco-mcp` | Workspace key de produção | `RequirePaidPlan = true` |

Usar workspaces separadas para staging e produção evita misturar conexões de teste com as de clientes. Confirmar se o Banco MCP permite isso dentro do mesmo plano.

## 9. App (Expo)

Telas:

1. **Contas conectadas:** lista de bancos com status, última sincronização e botão de reconectar em caso de erro.
2. **Conectar banco:** consentimento, depois abre `connect_url` com `expo-web-browser`. Retorno com `status`.
3. **Extrato importado:** lançamentos com marca de origem. Filtro por conta.
4. **Paywall:** tela do plano, integrada à decisão de cobrança.

Já existem no código: `src/api/openFinance.ts`, `src/lib/openFinance.ts` e `src/utils/openFinanceMerge.ts`. Falta a UI.

## 10. Decisões em aberto

| Decisão | Opções | Recomendação |
|---|---|---|
| Cobrança | Apple IAP (com RevenueCat) ou Stripe web | Apple IAP. É a exigência para assinatura vendida dentro do app iOS |
| "10 conexões por ciclo" | Ativas ao mesmo tempo ou novas por mês | Confirmar com o time de vendas antes de definir o limite por usuário |
| Limite de conexões por usuário | Valor fixo ou por plano | Começar com 2 |
| Órfãs | Só alertar, ou desconectar após prazo | Só alertar no início. Desconectar depois de ver o volume real |
| Prazo de erro | 7 dias (atual) | Manter |
| Carência por inadimplência | Dias até a desconexão | Definir com o preço final |
| XP | Suportada ou não | Confirmar com o Banco MCP antes de anunciar |

## 11. Ordem de implementação

**Fase 0: validar o provedor (bloqueante)**
1. Configurar o Railway com as variáveis da seção "Configuração" de `open-finance.md`.
2. Cadastrar o webhook (`PUT`).
3. Gerar uma connect session real e conectar uma conta própria.
4. Confirmar `client_ref` em `connection.created` e `custom_label` em `connections/list`. Se não vierem, a posse precisa passar pela tabela `openfinancesessions` (já prevista), e o desenho de 4.1 muda.
5. Registrar as respostas reais de contas e transações. Ajustar os mapeamentos e o sinal dos valores.

**Fase 1: persistência e webhook**
- Coleções `openfinanceconnections`, `openfinancesessions`, `webhook_events` e índices.
- Receptor de webhook com idempotência e vínculo validado.
- Testes: assinatura, duplicata, sessão ausente e `client_ref` divergente.

**Fase 2: sincronização**
- Fila de throttle, `transactions/list` paginado, upsert por `externalId`.
- Testes com `HttpMessageHandler` falso: 429, paginação e cursor sem avanço em falha.

**Fase 3: reconciliação e desconexão**
- Job de 6 horas, `DisconnectPending`, prazo de 7 dias, órfãs.
- Hook na exclusão de conta.

**Fase 4: cobrança**
- `subscriptions`, implementação de `IOpenFinanceEntitlement` com a opção escolhida, carência.

**Fase 5: app**
- Telas da seção 9 e consentimento.

**Fase 6: lançamento**
- Política de Privacidade, notas para a App Store, piloto com poucos usuários, acompanhamento de custo pelas métricas da seção 7.

## 12. Fora de escopo nesta fase

- Investimentos, empréstimos e faturas de cartão do Banco MCP. A API suporta, mas não entram no MVP.
- Deduplicação automática entre lançamentos manuais e importados.
- Categorização automática pelo provedor.
- Multi-moeda.
