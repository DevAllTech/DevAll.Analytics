# 📊 DevAllAnalytics (C# SDK)

Dashboard e planos: https://analytics.devalltech.com.br

**SDK oficial da DevAll Tech para envio de eventos para a plataforma DevAll Analytics.**  
Capture logs, erros, métricas e comportamentos dos seus aplicativos com facilidade em aplicações .NET.

![NuGet](https://img.shields.io/nuget/v/DevAllAnalytics.svg)
![License](https://img.shields.io/badge/license-MIT-blue)

---

## ✨ Recursos

- ✅ Envio de eventos por tipo (error, warning, info, log, metric, custom)
- ✅ Identificação por token do projeto
- ✅ Suporte a múltiplos ambientes (dev, staging, prod)
- ✅ Registro de payloads e informações do dispositivo
- ✅ `deviceId` persistente por instalação (rastreio de origem)
- ✅ URL da API configurável (self-hosted / staging)
- ✅ Retry automático com backoff exponencial em falhas (5xx / rede)
- ✅ Modo batch (`/events/batch`) com flush por tamanho e por tempo
- ✅ Truncamento automático de `message` em 500 caracteres
- ✅ `HttpClient` injetável para testes
- ✅ Paridade com o SDK Flutter (`devall_analytics`): mesmos nomes de evento e **o mesmo JSON enviado à API**
- ✅ Identidade do usuário, sessões, breadcrumbs, captura global de erros, fila offline persistente
- ✅ Sampling, rate limiting, `OnBeforeSend`, consentimento (LGPD/GDPR), telas com duração, gzip e destinos extras
- ✅ Leve e pronto para produção (sem dependências além do .NET)

---

## 🚀 Instalação

Via NuGet:

```bash
dotnet add package DevAllAnalytics
```

---

## 🛠️ Como usar

### 1. Crie uma instância com o token do seu projeto:

```csharp
using DevAll.Analytics;

var analytics = new DevAllAnalytics("SEU_TOKEN_DO_PROJETO");
```

### 2. Envie um evento:

```csharp
await analytics.TrackEventAsync(
    type: DevAllEventType.Error,
    environment: DevAllEnvironment.Dev,
    category: "Login",
    message: "Erro ao autenticar usuário",
    payload: new {
        email = "teste@exemplo.com",
        erro = "Senha inválida"
    }
);
```

O `deviceInfo` é preenchido automaticamente quando omitido. O `ip` é opcional
e só é enviado quando informado explicitamente.

---

## ⚙️ Configuração avançada

Passe um `DevAllAnalyticsOptions` no construtor:

```csharp
var analytics = new DevAllAnalytics("SEU_TOKEN", new DevAllAnalyticsOptions
{
    BaseUrl      = "https://api-logs.suaempresa.com/api/v1", // self-hosted
    EnableBatch  = true,                                     // agrupa eventos
    BatchSize    = 20,                                       // flush a cada 20
    FlushInterval = TimeSpan.FromSeconds(15),                // ...ou a cada 15s
    MaxRetries   = 3,                                        // tentativas em falha
    // HttpClient = meuHttpClient,                           // injeção p/ testes
});

// Envie eventos normalmente; em modo batch eles são enfileirados.
await analytics.TrackEventAsync(/* ... */);

// Force o envio do que está na fila:
await analytics.FlushAsync();

// Ao encerrar, o Dispose faz flush do que restou:
await analytics.DisposeAsync();
```

> 💡 Reutilize a mesma instância de `DevAllAnalytics` na aplicação. Quando você
> injeta um `HttpClient`, ele **não** é descartado pelo SDK (o dono é você).

---

## 🧩 Features (paridade com o SDK Flutter)

Tudo abaixo é opcional e vem desligado ou neutro por padrão, exceto a fila offline
(igual ao Flutter). Os nomes seguem o Flutter em PascalCase (`identify` → `Identify`).

| # | Feature | API (.NET) | Equivalente Flutter |
|---|---------|-----------|---------------------|
| 1 | Identidade do usuário | `Identify`, `ClearIdentity`, `CurrentUserId` | `identify`, `clearIdentity` |
| 2 | Sessões | `StartSession`, `EndSession`, `CurrentSessionId`, `SessionTimeout` | `startSession`, `endSession` |
| 3 | Breadcrumbs | `AddBreadcrumb`, `ClearBreadcrumbs`, `MaxBreadcrumbs` | `addBreadcrumb` |
| 4 | Captura global de erros | `CaptureUnhandledErrors`, `StopCapturingErrors` | `captureFlutterErrors` |
| 5 | Fila offline + conectividade | `EnableOffline`, `RetryOfflineEventsAsync`, `OfflinePendingCount` | `retryOfflineEvents` |
| 6 | Sampling | `SamplingRate` | `samplingRate` |
| 7 | `OnBeforeSend` / middleware | `OnBeforeSend`, `AddMiddleware` | `addMiddleware` |
| 8 | Rate limiting | `MaxEventsPerMinute` | `maxEventsPerMinute` |
| 9 | Lifecycle automático | `EnableLifecycleTracking`, `NotifyLifecycle` | `enableLifecycleTracking` |
| 10 | Consentimento | `SetConsent`, `IsConsentGranted()` | `setConsent` |
| 11 | Debug | `Debug`, `OnDebugEvent`, `DebugLog` | `DevAllDebugOverlay` |
| 12 | Telas + duração | `TrackScreen`, `EndScreen`, `CurrentScreen` | `trackScreen` |
| 13 | Compressão gzip | `EnableCompression` | `enableCompression` |
| 14 | Destinos adicionais | `IDevAllEventDestination`, `AddDestination` | `DevAllEventDestination` |

### 1. Identidade do usuário

```csharp
analytics.Identify("user-123", email: "ana@exemplo.com", name: "Ana");
// traits extras: analytics.Identify("user-123", traits: new Dictionary<string, object?> { ["plan"] = "pro" });
analytics.ClearIdentity(); // no logout
```

Todo evento passa a levar `userId` e `userTraits` (`email`, `name` e os traits extras).

### 2. Sessões

`StartSession()` gera um UUID; enquanto a sessão existe, todo evento leva `sessionId` e
`sessionStart`. Com `EnableLifecycleTracking` a sessão começa no `app_open` e termina ao pausar
(veja o item 9). Opcional (exclusivo do .NET, desligado por padrão): `SessionTimeout = TimeSpan.FromMinutes(30)`
abre uma sessão nova quando o próximo evento chega depois desse tempo de inatividade.

### 3. Breadcrumbs

Buffer circular (padrão 50, `MaxBreadcrumbs`) enviado em `breadcrumbs` **só nos eventos `error`**.
Cada evento enviado e cada `TrackScreen` também viram breadcrumb automaticamente.

```csharp
analytics.AddBreadcrumb("ui", "Clicou em Salvar", new { botao = "salvar" });
```

### 4. Captura global de erros (opt-in)

```csharp
analytics.CaptureUnhandledErrors(); // ou Options.CaptureUnhandledErrors = true
```

Escuta `AppDomain.UnhandledException` (categoria `crash.platform`) e
`TaskScheduler.UnobservedTaskException` (categoria `crash.task`) e envia um evento `error` com
`payload.source`, `payload.stackTrace` e `payload.breadcrumbs`. O SDK só **escuta**: não marca a exceção
como observada e não muda o comportamento padrão do app. Quando o runtime está encerrando, o envio é
esperado por até 3 s. Os handlers saem no `Dispose` (ou em `StopCapturingErrors`).

### 5. Fila offline persistente + conectividade

Eventos que falham por rede ou 5xx (depois dos retries) são gravados em
`%LOCALAPPDATA%/DevAllAnalytics/offline_events.json` (configurável em `StorageDirectory`) e reenviados em lotes de 25:
ao iniciar o SDK, a cada `OfflineRetryInterval` (2 min) e quando
`NetworkChange.NetworkAvailabilityChanged` avisa que a rede voltou (`RetryOnNetworkChange`).
Guarda até `MaxOfflineEvents` (500; descarta os mais antigos). 4xx não vai para a fila.

```csharp
var pendentes = analytics.OfflinePendingCount;
await analytics.RetryOfflineEventsAsync(); // manual
analytics.ClearOfflineEvents();
```

> ⚠️ A fila é gravada em disco em texto puro. Evite colocar dado sensível no `payload` (ou remova-o em `OnBeforeSend`).
> Para desligar: `EnableOffline = false`.

### 6. Sampling

`SamplingRate = 0.25` envia ~25% dos eventos (0.0 a 1.0; valores fora disso são ajustados).

### 7. `OnBeforeSend` / middleware

Cada evento passa pelos hooks, na ordem, antes de ir para a fila/envio. Devolva o evento (alterado ou não)
ou `null` para bloqueá-lo. O dicionário tem as mesmas chaves enviadas à API; `payload` e `deviceInfo`
chegam como `Dictionary<string, object?>` editáveis.

```csharp
var analytics = new DevAllAnalytics("TOKEN", new DevAllAnalyticsOptions
{
    OnBeforeSend = e =>
    {
        if (e["payload"] is Dictionary<string, object?> p) p.Remove("password");
        return (string?)e["category"] == "ruido" ? null : e;
    },
});
// ou: analytics.AddMiddleware(...), RemoveMiddleware(...), ClearMiddleware()
```

Se um hook lançar exceção, o evento é **bloqueado** (melhor perder o evento do que vazar o dado que o hook
era para remover).

### 8. Rate limiting

`MaxEventsPerMinute = 60` (janela deslizante de 1 min; excedentes são descartados em silêncio). `0` desliga.

### 9. Lifecycle automático

```csharp
var analytics = new DevAllAnalytics("TOKEN", new DevAllAnalyticsOptions { EnableLifecycleTracking = true });
// envia app_open agora e app_detached no Dispose/ProcessExit

// O host avisa as mudanças de estado (MAUI, WPF, WinForms...):
analytics.NotifyLifecycle(DevAllLifecycleState.Paused);  // app_paused: encerra a sessão
analytics.NotifyLifecycle(DevAllLifecycleState.Resumed); // app_resumed: abre sessão nova
```

Eventos: categoria `lifecycle`, tipo `info`, `message` = nome (`app_open`, `app_resumed`, `app_paused`,
`app_detached`, `app_inactive`, `app_hidden`) e `payload.lifecycle_event`. Opt-in porque cada evento conta na cota do plano.
Environment dos eventos automáticos: `AutoEventsEnvironment` (padrão `Prod`, como no Flutter).

### 10. Consentimento (LGPD/GDPR)

```csharp
analytics.SetConsent(false); // bloqueia TODOS os eventos, e persiste entre execuções
analytics.SetConsent(true);
bool? decisao = analytics.IsConsentGranted(); // null = ainda não decidiu (rastreio liberado, modelo opt-out)
```

### 11. Debug (sem overlay)

O .NET não tem UI, então no lugar do overlay do Flutter: `Debug = true` registra a atividade em
`analytics.DebugLog.Entries` (mais recentes primeiro), escreve em `System.Diagnostics.Debug` e chama
`OnDebugEvent`. Para usar `ILogger` sem dependência extra no SDK:

```csharp
OnDebugEvent = e => logger.LogDebug("[{Type}] {Message}", e.Type, e.Message),
```

### 12. Telas e métricas de performance

```csharp
analytics.TrackScreen("Home");    // eventos seguintes levam screen = "Home"
analytics.TrackScreen("Perfil");  // encerra a Home e envia: metric / screen_view / "Screen ended: Home" { screen, durationMs }
analytics.EndScreen();
```

### 13. Compressão gzip

`EnableCompression = true` comprime o corpo com `GZipStream` e envia `Content-Encoding: gzip`.

### 14. Destinos adicionais

```csharp
class SentryDestination : IDevAllEventDestination
{
    public string Name => "Sentry";
    public Task SendEventAsync(IReadOnlyDictionary<string, object?> evento) { /* encaminhar */ return Task.CompletedTask; }
}

analytics.AddDestination(new SentryDestination()); // ou Options.Destinations.Add(...)
```

Cada destino recebe uma cópia do evento (já depois do `OnBeforeSend`); um destino que falha não afeta os outros
nem o envio para a DevAll.

### Opções

| Opção | Padrão | |
|-------|--------|-|
| `EnableOffline` / `OfflineRetryInterval` / `MaxOfflineEvents` / `StorageDirectory` / `RetryOnNetworkChange` | `true` / 2 min / 500 / LocalAppData / `true` | fila offline |
| `SamplingRate` / `MaxEventsPerMinute` / `MaxBreadcrumbs` | 1.0 / 0 (off) / 50 | |
| `EnableCompression` | `false` | gzip |
| `EnableLifecycleTracking` / `SessionTimeout` / `CaptureUnhandledErrors` / `AutoEventsEnvironment` | `false` / `null` / `false` / `Prod` | eventos automáticos |
| `OnBeforeSend` / `Destinations` | `null` / vazio | extensibilidade |
| `Debug` / `OnDebugEvent` | `false` / `null` | debug |

`FlushAsync()` também espera os eventos automáticos (lifecycle, erro, tela) que ainda estão sendo enviados em
segundo plano. Chame `Dispose`/`DisposeAsync` ao encerrar: ele solta os handlers globais, envia `app_detached`
(se o lifecycle estiver ligado) e faz o flush.

### Diferenças em relação ao Flutter

- **Instância, não estático:** o Flutter usa `DevAllAnalytics.init(...)` estático; no .NET cada `DevAllAnalytics` tem seu estado.
- **Erros:** `AppDomain`/`TaskScheduler` no lugar de `FlutterError`/`PlatformDispatcher` (categorias `crash.platform` e `crash.task`; o Flutter usa `crash.flutter`/`crash.platform`).
- **Lifecycle:** sem `WidgetsBindingObserver`; o host chama `NotifyLifecycle`. O fim do processo envia `app_detached` (nome do Flutter).
- **Debug:** `OnDebugEvent`/`DebugLog` em vez do widget `DevAllDebugOverlay`.
- **Consentimento:** o .NET lê o valor persistido ao criar a instância, então uma revogação anterior vale logo no primeiro evento.
- **Hook que lança exceção** bloqueia o evento; o Flutter propaga a exceção.
- **`BatchSize`** acima de 100 vira 100 (limite da API em `/events/batch`).

### Mudanças na 0.2.0 (leia ao atualizar)

- A **fila offline vem ligada** (`EnableOffline = true`): eventos que falham passam a ser gravados em disco e reenviados. Para o comportamento antigo: `EnableOffline = false`.
- `timestamp` (e `sessionStart`) agora têm milissegundos (`2025-01-01T12:00:00.000Z`), igual ao Flutter.
- `deviceInfo.platform` padrão agora é `windows`/`linux`/`macos`/`android`/`ios` (antes era a descrição completa do SO, agora em `DevAllSystemInfo.OSDescription`).
- A API anterior (`TrackEventAsync`, `FlushAsync`, `Dispose`, `QueueLength`) continua igual.

---

## 🎯 Tipos de Evento

```csharp
public enum DevAllEventType {
    Error,
    Warning,
    Info,
    Log,
    Metric,
    Custom
}
```

---

## 🌐 Ambientes

```csharp
public enum DevAllEnvironment {
    Dev,
    Staging,
    Prod
}
```

---

## 📦 Publicado por [DevAll Tech](https://devalltech.com.br)

Este pacote é mantido oficialmente pela equipe da DevAll Tech.  
Soluções digitais para aplicativos, sistemas e integrações.

---

## 📝 License

MIT License © [DevAll Tech](https://devalltech.com.br)

---

Feito com 💙 por DevAll Tech