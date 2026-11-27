# ZeeVoice AI

Voice-powered Android assistant for phone tasks, everyday help and mobile money (Zambia first). Say **"Hey Zee"**, ask in plain language, and Zee calls, sets alarms, opens apps, reads notifications, or prepares payments that you confirm with your fingerprint and your provider's own PIN prompt.

```
mobile/                 React Native 0.88 + TypeScript app, Kotlin native module
src/ZeeVoice.Domain         Entities and the transaction state machine (no PIN fields, by design)
src/ZeeVoice.Application    Agent orchestrator, tool registry, transaction service, redaction, audit
src/ZeeVoice.Infrastructure EF Core/SQL Server, Identity + JWT, OpenAI client, payment providers, webhooks
src/ZeeVoice.API            ASP.NET Core Web API, SignalR hub, rate limiting, Swagger
tests/ZeeVoice.UnitTests    xUnit tests for the payment, safety and agent rules
```

## How a payment works

1. "Hey Zee, send K200 to 0977 123 456" → the speech is turned into text on the phone.
2. The AI agent calls `PreviewTransfer`. The backend validates the amount, limits and number, looks up the registered name, and stores a **preview**. Nothing is sent.
3. The app shows the server-generated details. The user taps **Confirm** and passes a biometric/device-credential check.
4. The app calls `POST /api/transactions/{id}/confirm` with an `Idempotency-Key`. **The AI has no tool that can do this.**
5. The provider prompts for the PIN on its own secure interface. The PIN never reaches ZeeVoice or the AI.
6. The result arrives by webhook (HMAC-verified) or by reconciliation polling. Zee speaks the actual result.

Safeguards: a retry with the same key never pays twice (also enforced by a unique DB index). A timeout marks the transaction `Uncertain`, and new payments are blocked until it is reconciled. Previews expire after 5 minutes. PINs, OTPs and passwords are stripped before anything is stored or sent to the model. Audit rows are append-only.

## Run the backend

Requires the .NET 10 SDK.

```bash
dotnet test                                   # 45 tests
dotnet run --project src/ZeeVoice.API --urls http://localhost:5080
# Swagger: http://localhost:5080/swagger
```

In Development it uses an in-memory database and the **SANDBOX** payment provider:

| Amount ends in | Sandbox behaviour |
|---|---|
| `.13` | provider times out → `Uncertain` → succeeds on reconciliation |
| `.66` | declined |
| anything else | pending → succeeds |

Recipients ending in `0000` are "not registered".

**SQL Server:** `docker compose up -d sqlserver`, then set `Database:Provider` to `SqlServer` (migrations are in `Infrastructure/Persistence/Migrations`; apply with `dotnet ef database update` or `Database:MigrateOnStartup=true`). `docker compose up` runs the API and SQL together.

**OpenAI:** without a key, only the local commands work (call, alarm, open app, battery, camera). To enable the full agent:

```bash
dotnet user-secrets --project src/ZeeVoice.API set "OpenAI:ApiKey" "sk-..."
```

`appsettings.Development.json` contains **development-only** placeholder secrets. Production values for `Jwt:SigningKey`, `ConnectionStrings:Default`, `OpenAI:ApiKey` and `Webhooks:Secrets:*` must come from a secrets store (Azure Key Vault or environment variables). The API refuses to start without a 32-byte signing key.

## Run the mobile app

Requires Android Studio (SDK 36, JDK 17+) and Node 22+.

```bash
cd mobile
npm install
npx react-native run-android      # with the API running; the emulator reaches it at 10.0.2.2:5080
```

Then, on the phone: grant the microphone permission. For the system assistant gesture, choose **Settings → Default apps → Digital assistant app → ZeeVoice AI**. Grant notification access to let Zee read notifications.

## Status

**Done (Phase 1 foundation, plus the core of Phases 2–5):** auth with rotating refresh tokens, device registration, tool registry (11 phone tools, 5 financial), agent loop with OpenAI tool calling and an offline fallback for basic commands, transaction preview/confirm/reconcile, webhooks, notifications, conversation history with deletion, and the app screens (sign-in, assistant, confirm card, activity, settings/permissions).

**Not done yet:**
- **Wake-word engine.** `WakeWordService` runs as a foreground microphone service with the listening notification, but uses `NoopWakeWordEngine`. Plug in Porcupine (needs a "Hey Zee" keyword plus an AccessKey) or openWakeWord.
- **Real MTN MoMo / Airtel Money adapters.** These need provider API access and sandbox credentials. Implement `IPaymentProvider`; the rows are seeded as disabled.
- **USSD module (Phase 6).** Depends on operator agreements.
- **SignalR client in the app.** The app polls for results today; the hub already exists.
- **Not yet built on a device:** the Android/Kotlin code has not been compiled on a machine with the Android SDK.
- Account recovery (password reset), contact-name → number lookup on the server side, multilingual (Bemba/Nyanja), and the Realtime voice API.
