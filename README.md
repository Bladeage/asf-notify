# ASFNotify

Push notifications for [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm).

[![License](https://img.shields.io/badge/license-Apache--2.0-blue.svg)](LICENSE.txt)
[![ASF](https://img.shields.io/badge/ArchiSteamFarm-V7.0.0.11%2B-blueviolet.svg)](https://github.com/JustArchiNET/ArchiSteamFarm)
[![.NET](https://img.shields.io/badge/.NET-11-512BD4.svg)](https://dotnet.microsoft.com/)

ASFNotify is a third-party ASF plugin that sends you a push when something happens to one of your bots: it gets disconnected, needs re-authentication, finishes farming, and so on. Handy if you run ASF headless with a bunch of accounts and don't want to watch the logs to notice a bot dropped off.

It can push to ntfy, Gotify and Apprise (any combination). Apprise on its own covers about 100 more services like Discord, Telegram, Slack, Matrix and email.

## Table of contents

- [Why ASFNotify](#why-asfnotify)
- [Supported backends](#supported-backends)
- [Reported events](#reported-events)
- [How it works](#how-it-works)
- [Requirements & compatibility](#requirements--compatibility)
- [Installation](#installation)
- [Configuration](#configuration)
  - [Configuration reference](#configuration-reference)
  - [Global vs. per-bot](#global-vs-per-bot)
  - [Message templating](#message-templating)
  - [Priority & tag mapping](#priority--tag-mapping)
- [Backend setup guides](#backend-setup-guides)
- [Testing your setup](#testing-your-setup)
- [Updating](#updating)
- [Building from source](#building-from-source)
- [Known limitations](#known-limitations)
- [FAQ](#faq)
- [Troubleshooting](#troubleshooting)
- [Related projects & references](#related-projects--references)
- [License](#license)

## Why ASFNotify

ASF runs fine unattended, but it never reaches out when something goes wrong: an account gets logged out, hits a rate limit, or needs re-authentication. The existing "ASF bots" are the other direction, you send commands in (Telegram relays and the like). I wanted the opposite, a small thing that pushes events out.

That's all this is. It hooks ASF's plugin event callbacks and forwards the interesting ones to a push service. The ASF core isn't touched, and you decide which events you actually want.

## Supported backends

| Backend | What it is | Config keys |
|---------|------------|-------------|
| [ntfy](https://ntfy.sh) | Simple pub/sub push service, public or self-hosted | `Ntfy.Url`, `Ntfy.Token` |
| [Gotify](https://gotify.net) | Self-hosted push server | `Gotify.Url`, `Gotify.Token` |
| [Apprise](https://github.com/caronc/apprise-api) | Notification gateway (REST) for Discord, Telegram, Slack, Matrix, email, and ~100 others | `Apprise.Url`, `Apprise.Tags` |

Enable any combination; each event goes to every configured backend. A backend counts as active once its minimum keys are present (see the [reference](#configuration-reference)).

Want Discord / Telegram / Slack? Run an [apprise-api](https://github.com/caronc/apprise-api) container, point `Apprise.Url` at it and let Apprise fan out. There are copy-paste examples in the [backend setup guides](#backend-setup-guides).

## Reported events

Each event is toggled through the `Events` config list. The default set is the low-noise "needs attention / job done / maintenance" selection; everything else is opt-in.

**Connection & session**

| Event | Default | Prio | Fires when |
|-------|:-------:|:----:|-------------|
| `Disconnected` | on | High | A bot is disconnected from Steam involuntarily *and is still offline two minutes later*. Short blips (the daily Steam disconnect, maintenance flaps) heal themselves and stay silent. Voluntary/ASF-initiated disconnects (`!stop`, shutdown, reconnect, i.e. `EResult.OK`) are ignored. Includes the Steam `EResult` reason. |
| `LoginAttention` | on | High | The bot needs you. Hard account states (ban, lock, suspension) report immediately; transient auth failures (bad password, 2FA mismatch) only after striking twice in a row without a successful login in between, because Steam also returns those during hiccups it recovers from on its own. When enabled it replaces `Disconnected` for those reasons so you don't get two pushes. Steam login throttling (`RateLimitExceeded`) also reports here, but only once per bot per day — see below. |
| `LoggedOn` | off | Low | A bot comes *back* online after an incident that was actually reported (`Disconnected` or `LoginAttention`). It closes the loop instead of narrating every routine reconnect. |

**Farming**

| Event | Default | Prio | Fires when |
|-------|:-------:|:----:|-------------|
| `FarmingFinished` | on | Normal | A bot completes a real farming session — it actually farmed cards and nothing is left. Includes a session summary (games and cards farmed). It does *not* fire when a bot merely checks its badges and finds nothing to farm (which ASF does at every login and every idle recheck). |
| `GameFarmingStarted` | off | Low | An individual game starts being farmed, with its name, remaining cards and queue position. Announced once per game per farming session; resuming the same game after a reconnect stays silent. |
| `GameFarmingFinished` | off | Low | All cards of an individual game have dropped. Several games finishing within the cooldown window are aggregated into one push instead of being dropped. |
| `MassFarmingStarted` | off | Low | The bot starts idling many games in parallel to reach `HoursUntilCardDrops` (ASF's "complex" algorithm). One summary push per farming session — game count, queue size, estimated time — never one per game. |
| `FarmingStopped` | off | Low | Farming is genuinely interrupted: a pause, a stop command, or the account being used elsewhere. Internal stop/start cycles, disconnects and the moment right before `FarmingFinished` are filtered out. |

**Trading** (ASFNotify only watches, it never accepts or declines a trade)

| Event | Default | Prio | Fires when |
|-------|:-------:|:----:|-------------|
| `TradeOffer` | on | Normal | An incoming offer that ASF leaves *pending* — one it won't accept or reject on its own, so it needs your review. Offers ASF resolves itself are covered by the two result events below. |
| `TradeAccepted` | off | Normal | ASF accepted one or more incoming offers. |
| `TradeRefused` | off | Low | ASF rejected or blacklisted one or more incoming offers. Offers ASF merely leaves pending count as `TradeOffer`, not as refused. |

**Account & social**

| Event | Default | Prio | Fires when |
|-------|:-------:|:----:|-------------|
| `AccountAlert` | on | High | Steam raised a *new* account alert (security/account status) for a bot. Deduplicated by pending count, so an unread alert isn't re-announced at every login. Only the fact that an alert exists is available, not its content. |
| `GiftReceived` | on | Normal | A *new* item is waiting in the bot's gift inbox — a real gift or a guest pass; Steam's counter can't tell which, so the message says so. Deduplicated by pending count: an unclaimed item no longer re-announces at every login (once per ASF restart at most, as a reminder). The type becomes known on acceptance — see the three events below. |
| `GiftAccepted` | on | Normal | The bot accepted a genuine gift. Detected by pairing the arriving complimentary license with a drop of the gift-inbox counter — a free-package claim never touches that inbox. Includes the game name. |
| `FreeLicenseAdded` | off | Low | The bot claimed a free promo license: free packages, guest passes, hardware promos. Chatty if you run automatic free-package claiming, hence opt-in. |
| `GamePurchased` | off | Normal | A license paid with a real payment method (PayPal, credit card, wallet, …) was added. Useful as a security signal: a purchase on an account that never buys is worth a look. |
| `GameRedeemed` | off | Normal | A bot redeemed a key (including keys forwarded internally between bots). The game name is resolved when possible, otherwise the package ID is shown. |

**Bot lifecycle**

| Event | Default | Prio | Fires when |
|-------|:-------:|:----:|-------------|
| `BotAdded` | off | Low | A new bot is created. The startup burst (every bot on each ASF start) is suppressed, so only genuine later additions notify. Gated by the global config, since per-bot config isn't loaded yet at this point. |
| `BotRemoved` | off | Low | A bot's config is deleted or renamed. Does not fire on shutdown. |

**ASF maintenance** (server-scoped: no specific bot, labelled `ASF`, gated by the global config only)

| Event | Default | Prio | Fires when |
|-------|:-------:|:----:|-------------|
| `AsfStarted` | on | Normal | ArchiSteamFarm finished starting up. Fires once per launch, so you know the process is back. |
| `AsfUpdated` | on | High | ASF finished self-updating (old to new version) and is about to restart. Explains the reconnect wave that follows. |
| `PluginUpdated` | on | Normal | ASF finished updating ASFNotify itself and is restarting to apply it. |

The two update events are sent synchronously right before ASF restarts, so they go out before the process exits.

So the default set is: `Disconnected`, `LoginAttention`, `FarmingFinished`, `TradeOffer`, `AccountAlert`, `GiftReceived`, `GiftAccepted`, `AsfStarted`, `AsfUpdated`, `PluginUpdated`. Override it with your own `Events` list (see [Configuration](#configuration)).

The rule behind the defaults: actionable alerts and rare lifecycle events are on; per-game and status chatter is opt-in. If you *want* the full farming narration, add the three farming events:

```jsonc
"Events": ["Disconnected", "LoginAttention", "FarmingFinished", "TradeOffer", "AccountAlert", "GiftReceived", "GiftAccepted", "AsfStarted", "AsfUpdated", "PluginUpdated", "GameFarmingStarted", "GameFarmingFinished", "MassFarmingStarted"]
```

> **Upgrading from 1.3.x?** `FarmingStarted` was split into `GameFarmingStarted` + `MassFarmingStarted`; an old `Events` list containing `FarmingStarted` maps to both for now (with a log notice). `FarmingFinished` no longer fires for "nothing to farm" — that was noise, and there is deliberately no replacement. `TradeOffer` (now pending-offers-only) is the one event newly on by default.

## How it works

A few things worth knowing:

- Handlers never block. ASF awaits plugin event handlers, so doing HTTP inside them would hold up your bots. Instead each handler builds a small notification object, drops it into a bounded in-memory queue and returns. One background task drains the queue and does the actual requests. A slow or dead notification server can't slow down or crash your bots.
- The queue is bounded (64 entries). If a backend is down and the queue fills up, the oldest entries are dropped and logged rather than growing memory forever.
- Cooldown. Steam drops connections in waves during maintenance, so to avoid a storm of pushes the plugin suppresses repeats of the same `(bot, event)` within a window (default 5 minutes, `CooldownMinutes: 0` turns it off).
- Noise control beyond the cooldown. Disconnects are debounced (reported only if the bot is still offline after two minutes), transient auth failures need two strikes before `LoginAttention` fires, gift/alert notifications are deduplicated by pending count, and farming events track the actual session so nothing is announced twice. The goal: every push is either actionable or genuinely news.
- One retry. A failed delivery is retried once, then logged and dropped. Nothing is persisted across ASF restarts; these are notifications, not an audit log.
- Requests go through ASF's own `WebBrowser`, so they pick up ASF's proxy, TLS and timeout settings. No separate `HttpClient`.
- Official ASF ships trimmed with reflection-based JSON serialization disabled. So the config is read straight off the JSON DOM (`JsonElement`) and payloads are written with `Utf8JsonWriter`, instead of `JsonSerializer` which isn't available at runtime. Skipping this is a classic way to get a plugin that loads and then throws on first use.

## Requirements & compatibility

- ArchiSteamFarm V7.0.0.11 (the version this build targets) or a compatible V7.x release on .NET 11. Verified live against V7.0.0.11. ASF V7 changed the plugin API, so V6 needs ASFNotify 1.4.x.
- Any ASF variant/OS that loads plugins (generic `linux-x64`/Docker, `win-x64`, etc.). Only one managed DLL is deployed and there are no native dependencies.
- ASF loads a plugin only if it was built against a compatible major version. If you move ASF across a major version, grab a matching ASFNotify build.

## Installation

1. Download the latest `ASFNotify.zip` from the [releases](https://github.com/Bladeage/asf-notify/releases) page, or [build it yourself](#building-from-source).
2. Extract it into your ASF `plugins` directory so you end up with:
   ```
   <ASF>/plugins/ASFNotify/ASFNotify.dll
   ```
   On the Docker image that's the mounted `plugins` volume, e.g. `./archisteamfarm/plugins/ASFNotify/ASFNotify.dll`.
3. Add an [`ASFNotify` config block](#configuration) to your `ASF.json` and/or a bot config.
4. Restart ASF. On startup you should see something like:
   ```
   InitPlugins() Loading ASFNotify V1.4.0.0...
   [ASFNotify] v1.4.0.0 loaded.
   [ASFNotify] Active backends: … . Reported events: … .
   ```

Deploy only `ASFNotify.dll`. Don't copy `ArchiSteamFarm.dll` or any shared framework assemblies into the plugin folder; that breaks assembly identity and the plugin won't load.

## Configuration

ASFNotify reads a single object under the top-level `ASFNotify` key. Put it in `config/ASF.json` for global settings, and/or in a bot config (`config/<BotName>.json`) to override per bot. Missing keys just disable the matching feature.

### Minimal (Gotify)

```jsonc
{
  // ... your usual ASF.json ...
  "ASFNotify": {
    "Gotify": {
      "Url": "https://gotify.example.com",
      "Token": "AbCdEf0123456789"
    }
  }
}
```

### Full example (all backends and options)

```jsonc
{
  "ASFNotify": {
    "Ntfy": {
      "Url": "https://ntfy.sh/my-secret-asf-topic",
      "Token": ""                        // optional; Bearer token for protected topics
    },
    "Gotify": {
      "Url": "https://gotify.example.com",
      "Token": "AbCdEf0123456789"        // Gotify application token (required)
    },
    "Apprise": {
      "Url": "http://apprise:8000/notify/asf",   // persistent apprise-api config key
      "Tags": null                        // optional Apprise tag filter, e.g. "admins"
    },
    "Events": ["Disconnected", "LoginAttention", "FarmingFinished", "AccountAlert", "GiftReceived", "TradeOffer", "AsfUpdated"],
    "CooldownMinutes": 5,                 // 0 disables the cooldown
    "Templates": {                        // optional per-event message overrides
      "Disconnected": "{Bot} went offline: {Reason}"
    }
  }
}
```

### Configuration reference

| Key | Type | Default | Notes |
|-----|------|---------|-------|
| `Ntfy.Url` | string (URL) | — | Full topic URL, e.g. `https://ntfy.sh/<topic>`. The topic is the URL path. Active when it includes a topic path; a bare host like `https://ntfy.sh` counts as not configured. |
| `Ntfy.Token` | string | — | Optional token for protected topics, sent as `Authorization: Bearer …`. Never logged. |
| `Gotify.Url` | string (URL) | — | Gotify base URL, no path, e.g. `https://gotify.example.com`. |
| `Gotify.Token` | string | — | Gotify application token. Active when both `Url` and `Token` are set. Never logged. |
| `Apprise.Url` | string (URL) | — | apprise-api notify endpoint, e.g. `http://host:8000/notify/<key>`. Active when set. |
| `Apprise.Tags` | string | — | Optional comma-separated Apprise tag filter. |
| `Events` | string[] | *(see [Reported events](#reported-events))* | Which events to report. Valid names: `Disconnected`, `LoginAttention`, `LoggedOn`, `GameFarmingStarted`, `GameFarmingFinished`, `MassFarmingStarted`, `FarmingFinished`, `FarmingStopped`, `TradeOffer`, `TradeAccepted`, `TradeRefused`, `AccountAlert`, `GiftReceived`, `GiftAccepted`, `FreeLicenseAdded`, `GamePurchased`, `GameRedeemed`, `BotAdded`, `BotRemoved`, `AsfStarted`, `AsfUpdated`, `PluginUpdated`. Case-insensitive; unknown names are ignored (the legacy `FarmingStarted` maps to the two new farming-start events for now). |
| `CooldownMinutes` | number (0–255) | `5` | Minimum minutes between two notifications for the same bot and event. `0` disables it. |
| `Templates` | object | — | Per-event message overrides, keyed by event name. See [templating](#message-templating). |

All keys are optional and case-insensitive. With no backend configured, the plugin logs a notice at startup and stays idle.

### Global vs. per-bot

The effective config for a bot is the global config with the bot's config on top, merged property by property: any value set in the bot config wins, anything missing falls back to global.

Note that a per-bot `Events` (or `Templates`) value replaces the global one, it doesn't append.

Example: a global Gotify target for everything, but route one chatty account to its own ntfy topic and also notify on its logins:

```jsonc
// config/MyBot.json
{
  "ASFNotify": {
    "Ntfy": { "Url": "https://ntfy.sh/just-this-bot" },
    "Events": ["Disconnected", "FarmingFinished", "LoggedOn"]
  }
}
```

### Message templating

If `Templates` has an entry for an event, its string replaces the default message for that event. Placeholders (case-insensitive):

| Placeholder | Value | Available for |
|-------------|-------|---------------|
| `{Bot}` | Bot name | all events |
| `{SteamID}` | Bot's SteamID64 | all events |
| `{Reason}` | Disconnect reason (`EResult`) | `Disconnected`, `LoginAttention` |
| `{Game}` | Game name(s) | `GameFarmingStarted`, `GameFarmingFinished` |
| `{CardsRemaining}` | Cards left for the game | `GameFarmingStarted` |
| `{QueueCount}` | Games left in the farming queue | `GameFarmingStarted`, `GameFarmingFinished` |
| `{Count}` | Games in the batch / games farmed | `MassFarmingStarted`, `FarmingFinished` |
| `{Cards}` | Cards farmed this session | `FarmingFinished` |
| `{Hours}` | The `HoursUntilCardDrops` threshold | `MassFarmingStarted` |
| `{TotalGames}` / `{TotalCards}` | Queue totals at batch start | `MassFarmingStarted` |
| `{TimeRemaining}` | Estimated time for the queue | `MassFarmingStarted` |
| `{FarmedSomething}` | Always `True` (deprecated; the event no longer fires otherwise) | `FarmingFinished` |

Only the message body is templated; the title (and its emoji) is generated per event. Server-scoped events (`AsfStarted`, `AsfUpdated`, `PluginUpdated`) use fixed messages and aren't templated.

### Priority & tag mapping

Each event has an abstract priority (Low / Normal / High) that each backend maps to its own scale:

- ntfy: Low → `2`, Normal → `3`, High → `5`
- Gotify: Low → `2`, Normal → `5`, High → `8`
- Apprise has no numeric priority; the message type (below) drives its colour/icon.

Each event also gets a fitting ntfy tag (emoji) and Apprise type:

| Event | Prio | ntfy tag | Apprise type |
|-------|:----:|----------|:------------:|
| `Disconnected` | High | `warning` | `warning` |
| `LoginAttention` | High | `rotating_light` | `failure` |
| `AccountAlert` | High | `rotating_light` | `failure` |
| `AsfUpdated` | High | `arrow_up` | `info` |
| `LoggedOn` | Low | `white_check_mark` | `success` |
| `GameFarmingStarted` | Low | `seedling` | `info` |
| `GameFarmingFinished` | Low | `black_joker` | `success` |
| `MassFarmingStarted` | Low | `arrow_double_up` | `info` |
| `FarmingFinished` | Normal | `tada` | `success` |
| `FarmingStopped` | Low | `octagonal_sign` | `warning` |
| `TradeOffer` | Normal | `handshake` | `info` |
| `TradeAccepted` | Normal | `white_check_mark` | `success` |
| `TradeRefused` | Low | `no_entry` | `warning` |
| `GiftReceived` | Normal | `gift` | `success` |
| `GiftAccepted` | Normal | `gift` | `success` |
| `FreeLicenseAdded` | Low | `free` | `info` |
| `GamePurchased` | Normal | `shopping_cart` | `info` |
| `GameRedeemed` | Normal | `video_game` | `success` |
| `BotAdded` | Low | `heavy_plus_sign` | `success` |
| `BotRemoved` | Low | `heavy_minus_sign` | `warning` |
| `AsfStarted` | Normal | `rocket` | `success` |
| `PluginUpdated` | Normal | `arrow_up` | `info` |

## Backend setup guides

### ntfy

1. Pick a hard-to-guess topic name (topics on `ntfy.sh` are public unless you self-host with access control).
2. Set `Ntfy.Url` to `https://ntfy.sh/<your-topic>` (or your self-hosted `https://ntfy.example.com/<topic>`).
3. Subscribe to the topic in the ntfy app or web UI.
4. For protected topics, create an access token and put it in `Ntfy.Token`. A publish-only token is enough.

### Gotify

1. In Gotify, create an Application (Apps → Create Application) and copy its token.
2. Set `Gotify.Url` to the server base URL (e.g. `https://gotify.example.com`) and `Gotify.Token` to that application token.
3. Log in to the Gotify app or web UI to receive messages.

### Apprise → Discord, email, Telegram, Slack, and ~100 more

ntfy and Gotify are posted to directly. Everything else (Discord, email, Telegram, Slack, Matrix, …) goes through Apprise: ASFNotify posts each event to your apprise-api instance, which fans it out to the service URLs you configured there.

1. Run apprise-api:
   ```bash
   docker run -d -p 8000:8000 --name apprise caronc/apprise:latest
   ```
2. Open its web UI (`http://<host>:8000`), create a persistent configuration under a key (e.g. `asf`), and add one service URL per line, for example:
   ```
   discord://WebhookID/WebhookToken
   mailtos://myuser:my-app-password@gmail.com
   tgram://123456:ABC-bottoken/987654321
   ```
3. Point ASFNotify at that config key:
   ```jsonc
   "Apprise": { "Url": "http://<host>:8000/notify/asf" }
   ```
   Now every event reaches all three (Discord, email, Telegram) at once.

Popular service URL formats to add to the Apprise config:

| Service | Apprise URL | Where to get the credentials |
|---------|-------------|------------------------------|
| Discord | `discord://WebhookID/WebhookToken` | Channel → Edit → Integrations → Webhooks; the URL ends in `…/webhooks/<id>/<token>` |
| Email (Gmail) | `mailtos://user:app-password@gmail.com` | Google Account → Security → App passwords |
| Email (any SMTP) | `mailtos://user:pass@smtp.host:587?to=you@example.com` | Your mail provider's SMTP settings |
| Telegram | `tgram://bot-token/chat-id` | `@BotFather` for the token; message the bot once, then read its chat id |
| Slack | `slack://TokenA/TokenB/TokenC/#channel` | Slack app → Incoming Webhooks |
| Microsoft Teams | `msteams://TokenA/TokenB/TokenC/` | Teams channel → Workflows / incoming webhook |
| Matrix | `matrixs://user:pass@matrix.org` | Your Matrix homeserver account |
| Pushover | `pover://user-key@app-token` | pushover.net dashboard |
| Signal | `signal://host:port/from-no/to-no` | A running signal-cli REST API |
| Webhook (JSON) | `json://host/path` | Any endpoint that accepts a JSON POST |

Apprise supports around 100 services (SMS, Rocket.Chat, Home Assistant, Pushbullet, Twilio, Mattermost, ntfy, Gotify, and more). The [Apprise wiki](https://github.com/caronc/apprise/wiki) has the full list and each service's exact parameters.

Tip: give a URL a tag in the Apprise config and set `"Apprise": { "Tags": "…" }` in ASFNotify to route notifications to only the tagged subset.

## Testing your setup

From any Steam chat with the bot, or the ASF web-UI command box, send:

```
notifytest
```

Requires `Master` access. ASFNotify sends a test notification through every configured backend for that bot and replies with a per-backend result, e.g.:

```
[ASFNotify] Test → ntfy: OK | Gotify: OK
```

`FAILED` means the HTTP request didn't succeed; check the URL/token and the ASF log for the exact status code.

## Updating

ASFNotify implements ASF's `IGitHubPluginUpdates` interface (`RepositoryName = "Bladeage/asf-notify"`). If you enable plugin updates in ASF (`PluginsUpdateMode` / `PluginsUpdateList` in `ASF.json`), ASF updates ASFNotify from this repo's GitHub releases and matches the release asset to your ASF version. See [ASF plugin updates](https://github.com/JustArchiNET/ArchiSteamFarm/wiki/Plugins#updating-plugins).

## Building from source

You need the .NET 11 SDK, or just Docker. ArchiSteamFarm is a git submodule pinned to the targeted ASF version.

```bash
git clone --recursive https://github.com/Bladeage/asf-notify.git
cd asf-notify
dotnet publish ASFNotify -c Release -o out
# -> out/ASFNotify.dll   (copy into <ASF>/plugins/ASFNotify/)
```

If you forgot `--recursive`:

```bash
git submodule update --init --recursive
```

<details>
<summary>Build with Docker (no local SDK)</summary>

```bash
docker run --rm -v "$PWD:/src" -w /src -u "$(id -u):$(id -g)" \
  -e HOME=/tmp -e DOTNET_CLI_HOME=/tmp \
  mcr.microsoft.com/dotnet/sdk:11.0 \
  dotnet publish ASFNotify -c Release -o out
```

The first build also compiles ArchiSteamFarm and takes a few minutes; later builds are quick. Mount a NuGet cache (`-v <cache>:/tmp/.nuget -e NUGET_PACKAGES=/tmp/.nuget`) to speed up repeat builds.
</details>

The `DebugFast` config skips analyzers for fast iteration; `Release` runs the full analyzer set and treats warnings as errors.

## Known limitations

- Steam Guard / 2FA prompts aren't reported directly. ASF has no plugin callback for an "input needed" state. `LoginAttention` is the closest proxy: it classifies auth-related disconnect reasons (bad password, 2FA, ban) and flags them high-priority. It can't catch a prompt that isn't preceded by such a disconnect.
- Steam user-notification events carry no detail. `GiftReceived` and `AccountAlert` come from Steam's notification feed, which only signals how many notifications of that type are pending, not what they are — in particular, the gift inbox counts real gifts and guest passes together. The license classification (`GiftAccepted` / `FreeLicenseAdded` / `GamePurchased` / `GameRedeemed`) tells them apart, but only once an item is accepted into the library.
- The per-game farming events observe ASF's live farming collections through their change event; getting at it requires assuming ASF's concrete collection types (an implementation detail, not a plugin contract). The access is guarded and falls back to 60-second polling if an ASF update ever changes those types — worst case the per-game pushes arrive up to a minute late.
- Deduplication state (pending gift/alert counts, per-session announced games, incident flags) is in-memory. After an ASF restart a still-unclaimed gift or unread alert is re-announced once — a reminder by design — and the farming session state starts fresh.
- `GameRedeemed` name resolution is best-effort. The Steam license list only carries package IDs; the game name is looked up via PICS and may occasionally fall back to the package ID (e.g. if PICS doesn't respond). Free-package grants and gifts (both "complimentary" licenses) are excluded by payment method, so it targets actual key redemptions; genuine gifts are reported by `GiftReceived`.
- Card-drop progress, per-license changes, mobile-confirmation prompts and an ASF-process-down alert aren't available, because ASF has no plugin callback for them. A dead process can't push its own alert either; use an external heartbeat for that.
- Best-effort, not a guaranteed log. If a backend is unreachable the notification is retried once, then dropped and logged. Nothing survives an ASF restart.
- Config is readable through ASF's IPC. Prefer publish-only / scoped tokens for ntfy and Gotify.
- Version coupling. A plugin built against one ASF major version may not load on another (see [compatibility](#requirements--compatibility)).

## FAQ

**Does this work with the official ASF Docker image?**
Yes. Mount the plugin at `plugins/ASFNotify/ASFNotify.dll` in your plugins volume and restart the container.

**Can I get notifications on Discord, email, Telegram, Slack, …?**
Yes, through Apprise: run an apprise-api instance, add those service URLs to a persistent config, and point `Apprise.Url` at it. Copy-paste examples for the popular ones are in [Backend setup guides → Apprise](#apprise--discord-email-telegram-slack-and-100-more).

**Can I use more than one backend at once?**
Yes. ntfy, Gotify and Apprise are independent; configure any combination and each notification goes to all of them.

**Will login notifications spam me?**
No. `LoggedOn` only fires as a recovery notice after an incident that was actually pushed (`Disconnected` or `LoginAttention`), so at most one "back online" per reported outage. Routine reconnects — Steam does several a day — never notify, and short blips don't even produce the `Disconnected` in the first place (two-minute debounce).

**Will this slow down or destabilize my bots?**
No. Handlers don't block on the network; they enqueue and return, and a background worker does the sending. A dead notification server can't affect farming or logins.

**What happens if my notification server is down?**
The delivery is retried once, then logged as a warning and dropped. The bots are unaffected and the plugin keeps running.

**Are my tokens safe?**
They're never written to the log. But ASF config is readable through ASF's IPC API, so use scoped/publish-only tokens where the backend supports it (ntfy tokens can be publish-only; Gotify application tokens can only post).

**Can different bots notify different targets?**
Yes. Put a global config in `ASF.json` and override per bot in `config/<BotName>.json`. The two are merged, bot wins.

**Can I change the wording of the messages?**
Yes, with the `Templates` map and the placeholders listed under [templating](#message-templating) (`{Bot}`, `{Reason}`, `{Game}`, and so on). The title/emoji is generated automatically.

**What's the difference between `FarmingFinished` and `FarmingStopped`?**
`FarmingFinished` fires when a bot completes a real farming session — cards were farmed and none are left — with a summary of what it farmed. `FarmingStopped` fires when farming is genuinely interrupted, e.g. the account starts playing a game or you pause it. The latter is noisier, so it's off by default.

**How does ASFNotify tell a real gift from a free promo?**
By how the license enters the account: a key → `GameRedeemed`; a real payment method → `GamePurchased`; guest passes and hardware promos → `FreeLicenseAdded`. Gifts and free packages both arrive as "complimentary" licenses, which Steam's license data genuinely cannot tell apart — so the plugin pairs the license with the gift-inbox counter: if the pending-gift count dropped around the same moment, an inbox item was accepted and it's a `GiftAccepted`; otherwise it's a claimed free package (`FreeLicenseAdded`). The *pending* inbox itself doesn't reveal the type either, so `GiftReceived` honestly says "gift or guest pass" until the item is accepted.

**Why don't I get "nothing left to farm" pushes anymore?**
Because they weren't news: ASF checks the badges at every login and every idle recheck, and for an already-farmed account each of those checks used to produce a "finished farming" push claiming a session that never happened. Since 1.4.0 `FarmingFinished` reports only sessions that actually farmed. There's deliberately no replacement event for the idle case.

**What is `LoginAttention` and how is it different from `Disconnected`?**
`LoginAttention` is a higher-signal `Disconnected`: it only fires when the disconnect reason means the bot actually needs you (wrong password, 2FA, ban, access denied). When enabled it reports those specific disconnects as `LoginAttention` instead of `Disconnected`, so you don't get two pushes. If it's disabled, those cases fall back to a plain `Disconnected`.

**Why do I only get one push a day when a bot is rate limited?**
When Steam throttles a bot's logins (`RateLimitExceeded`), ASF retries by itself every few minutes and the throttle can last for hours, which would otherwise mean a push per retry all day. That case is reported once per bot per local day, and again the next day if the bot is still stuck. Nothing about it needs you to act, so a single reminder that the bot isn't farming is the point.

**Does ASFNotify accept or decline trades / friend requests?**
No, it only watches. The trade and friend-request hooks always return "not handled", so ASF's own behaviour is never changed.

**Can one trade produce two pushes?**
No. The three trade events split the space cleanly: `TradeOffer` covers only offers ASF leaves pending (needs your review), while `TradeAccepted`/`TradeRefused` cover offers ASF resolved on its own. Any single offer matches exactly one of them.

**Will `BotAdded` spam me every time ASF restarts?**
No. `BotAdded` suppresses the startup burst (the one-per-bot batch while ASF loads), so it only notifies for genuine additions afterwards. `BotRemoved` only fires when a config is actually deleted or renamed, not on shutdown.

**Do the `AsfUpdated` / `PluginUpdated` notifications reach me before ASF restarts?**
They're sent synchronously (with a short timeout) when ASF signals the update finished, rather than through the background queue, so they go out before the process restarts. They're server-scoped (labelled `ASF`) and use the global config only.

**Which ASF version do I need?**
A V7.x release on .NET 11 (this build targets V7.0.0.11, verified against it). Plugins must match ASF's major version; for ASF V6 use ASFNotify 1.4.x.

**How do I test that it delivers?**
Send `notifytest` (Master access). It pushes a test through every configured backend and reports `OK`/`FAILED` per backend.

**Is this affiliated with ArchiSteamFarm?**
No, it's an independent third-party plugin. Report ASFNotify issues here, not to the ASF project.

## Troubleshooting

- Plugin doesn't load: check the ASF startup log for `Loading ASFNotify …`. A `ReflectionTypeLoadException` or MEF/composition error usually means an ASF version mismatch; use a build matching your ASF version. Make sure the file is at `plugins/ASFNotify/ASFNotify.dll`.
- `No global backend configured`: ASF loaded the plugin but found no valid backend. Check the `ASFNotify` block exists and a backend has its required keys (ntfy: `Url` with a topic path; Gotify: `Url` + `Token`; Apprise: `Url`).
- No notifications arrive: run `notifytest`. If it says `FAILED`, verify the URL/token and look for `[ASFNotify] … responded with HTTP …` in the log. If it says `OK` but nothing arrives, check that you're subscribed to the right topic/app.
- Fewer notifications than expected: the cooldown (default 5 min) suppresses repeats for the same bot and event. Lower `CooldownMinutes` or set it to `0` while testing.
- Nothing on clean shutdowns: that's intentional; ASF-initiated disconnects (`EResult.OK`) aren't reported, only involuntary ones.

## Changelog

Release history is in [CHANGELOG.md](CHANGELOG.md).

## Related projects & references

ArchiSteamFarm:
- [ArchiSteamFarm](https://github.com/JustArchiNET/ArchiSteamFarm), the Steam card farming bot this plugin extends
- [Plugins overview (wiki)](https://github.com/JustArchiNET/ArchiSteamFarm/wiki/Plugins)
- [Plugin development (wiki)](https://github.com/JustArchiNET/ArchiSteamFarm/wiki/Plugins-Development)
- [Third-party plugin list (wiki)](https://github.com/JustArchiNET/ArchiSteamFarm/wiki/Third-party)
- [ASF-PluginTemplate](https://github.com/JustArchiNET/ASF-PluginTemplate), the scaffold this repo started from
- [Configuration (wiki)](https://github.com/JustArchiNET/ArchiSteamFarm/wiki/Configuration)

Notification backends:
- [ntfy](https://ntfy.sh) · [docs](https://docs.ntfy.sh)
- [Gotify](https://gotify.net) · [docs](https://gotify.net/docs/)
- [Apprise](https://github.com/caronc/apprise) · [apprise-api](https://github.com/caronc/apprise-api) · [service URLs](https://github.com/caronc/apprise/wiki)

## License

[Apache-2.0](LICENSE.txt). Not affiliated with, endorsed by, or supported by the ArchiSteamFarm project.
