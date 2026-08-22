# 📊 DevAllAnalytics (C# SDK)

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
- ✅ Leve e pronto para produção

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