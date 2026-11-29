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
dotnet test                                   # 62 tests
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

## What needs a key (and what doesn't)

| Feature | Needs | Without it |
|---|---|---|
| "Hey Zee" wake word | Nothing. Vosk runs offline on the phone; the ~40 MB model downloads the first time it is switched on | — |
| Speech to text / text to speech | Nothing. Android's built-in recogniser and voice | — |
| Phone commands (open app, call, alarm, battery, camera) | Nothing. Matched on the server without AI | — |
| Everything else the assistant understands, payments by voice | `OpenAI:ApiKey` | Only the phone commands above work |
| Realtime (speech-to-speech) sessions | `OpenAI:ApiKey` | `POST /api/assistant/realtime/session` returns 503 |
| MTN MoMo | `Payments:MtnMomo` Collection + Disbursement credentials from momodeveloper.mtn.com | `MTN_ZM` stays disabled |
| Airtel Money | `Payments:AirtelMoney` client id/secret + encrypted merchant disbursement PIN from developers.airtel.africa | `AIRTEL_ZM` stays disabled |
| Password reset SMS | `AfricasTalking:Username` + `ApiKey` | Development: the code is written to the server log. Production: not sent |
| USSD menu | `Ussd:Enabled`, `Ussd:CallbackSecret`, plus a short code from the operators via Africa's Talking | Endpoint returns 404 |

A provider row is enabled automatically at startup when its credentials are present, and disabled when they are not. Test the MTN sandbox (`TargetEnvironment: sandbox`, `Currency: EUR`) and Airtel UAT end to end before pointing at production.

**How MTN and Airtel payments work:** ZeeVoice acts as the merchant. It asks the provider to collect *amount + fee* from the sender, and the provider shows the sender its own PIN prompt. Once that succeeds, ZeeVoice pays *amount* to the recipient from its merchant wallet. Both steps use ids derived from the transaction id, so a retry can't pay twice. If the sender is debited but the payout fails, the transaction stays `Uncertain` (never "failed"), new payments are blocked, and a critical log line asks operations to refund or complete it.

**USSD:** register `https://<host>/api/ussd/africastalking?key=<CallbackSecret>` as the callback. Menu: 1 Send money (number → amount → confirm), 2 Last payment status. The network vouches for the caller's number; confirming only triggers the provider's PIN prompt on that same phone.

`appsettings.Development.json` contains **development-only** placeholder secrets. Production values for `Jwt:SigningKey`, `ConnectionStrings:Default`, `OpenAI:ApiKey` and `Webhooks:Secrets:*` must come from a secrets store (Azure Key Vault or environment variables). The API refuses to start without a 32-byte signing key.

## Run the mobile app

Requires Android Studio (SDK 36, JDK 17+) and Node 22+.

```bash
cd mobile
npm install
npx react-native run-android      # with the API running; the emulator reaches it at 10.0.2.2:5080
```

Then, on the phone: grant the microphone permission. For the system assistant gesture, choose **Settings → Default apps → Digital assistant app → ZeeVoice AI**. Grant notification access to let Zee read notifications.

**"Hey Zee":** turn on *Listen for "Hey Zee"* in Settings. The first time, the phone downloads the offline speech model (~40 MB; the notification shows progress). After that:
- app open → Zee starts listening straight away;
- app in the background and Zee is the default digital assistant → the assistant screen opens over whatever you're doing;
- otherwise → a "Hey! I'm listening" notification opens Zee.

The wake-word listener hands the microphone to Android's speech recogniser while you talk, and takes it back about 1.5 seconds after the conversation ends.

## Status

**Done:** auth with rotating refresh tokens, device registration, tool registry (11 phone tools, 5 financial), agent loop with OpenAI tool calling and an offline fallback for basic commands, transaction preview/confirm/reconcile, webhooks, notifications, conversation history with deletion, and the app screens (sign-in, assistant, confirm card, activity, settings/permissions). Also:
- **Wake word** with Vosk (offline, no key), including microphone hand-off and three ways of opening Zee.
- **MTN MoMo and Airtel Money adapters** (collect-then-payout). Written against the published APIs but **not yet run against either provider**: there are no credentials yet.
- **USSD menu** (Africa's Talking format). Going live needs a short code.
- **Live updates in the app** over SignalR (transaction state and notifications), with slow polling as a fallback.
- **Password reset** with a 6-digit SMS code. A code works once, 5 wrong codes lock the account for 15 minutes, a successful reset signs out every device, and responses never reveal whether an email exists.
- **Saved recipients**: after a successful transfer, "send K50 to Mary" resolves Mary's number on the server, asks which one when the name is ambiguous, and asks for the number when it's unknown. Listed and deletable in Settings (`GET/DELETE /api/payees`).
- **Bemba and Nyanja replies** (language setting), plus a few local verbs (*tsegula*, *fungula*, *imbila*) for offline commands. These need review by native speakers.
- **Realtime voice** (Settings → *Realtime voice (beta)*): a phone-call-style conversation with the OpenAI Realtime model over WebRTC. The server mints a 10-minute key with Zee's instructions and tools fixed (`POST /api/assistant/realtime/session`). Every tool call goes back through `POST /api/assistant/realtime/tools`, so payments are still preview-only and need the on-screen confirm with fingerprint. The wake word pauses during the call, audio goes to the loudspeaker with echo cancellation, and the call hangs up after 60 s of silence or 15 minutes. If the server has no OpenAI key, the app falls back to standard voice. It also works in the web preview (`npm run web`) with a headset.
- **Test APK**: every push to `main` that touches `mobile/` builds an APK on GitHub Actions and publishes it at [releases/android-latest](https://github.com/Zondani-Nyirenda/ZeeVoice/releases/tag/android-latest). On the sign-in screen, tap *Server: … · Change* and enter your PC's Wi-Fi address (e.g. `http://192.168.1.20:5080`) while the backend isn't hosted.

**Still open:**
- **Host the backend** on an HTTPS server, then remove plain-http support (`network_security_config.xml`) and sign builds with a private release key.
- **Provider and operator access:** MTN and Airtel credentials, an Africa's Talking account for SMS, and a USSD short code.
- **Tests on a real phone,** especially wake-word accuracy in noisy places. If Vosk isn't accurate enough, the upgrade is a trained "Hey Zee" keyword with Porcupine (needs a Picovoice AccessKey) or openWakeWord, behind the same `WakeWordEngine` interface.
