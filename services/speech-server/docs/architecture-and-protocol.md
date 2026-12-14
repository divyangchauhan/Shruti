# Shruti Speech Server — Architecture & Protocol (v1)

This document specifies the design, LAN protocol, storage layout, and client integration plan for `shruti-speech-server`, a self-hosted speech recognition server that both the Windows desktop app (`src/`) and the Android app / voice keyboard (`apps/android/`) can connect to on a trusted local network.

For hardware comparisons (dedicated NVIDIA GPU PC vs. Raspberry Pi 5 with AI HAT+ 2) and benchmarking methodology, see [Hardware for a local dictation server](../../../docs/research/local-dictation-server-hardware.md).

---

## 1. Scope

### Included in v1
- **Command-line server on a trusted LAN:** Start locally on a Linux or Windows host and pair Windows and Android Shruti clients with the server address and a one-time pairing code.
- **Plain LAN transport:** HTTP and WebSocket over the local network (no public internet exposure).
- **Audio streaming with single final transcript:** Clients stream 16 kHz mono PCM16 audio over WebSocket as the user speaks; the server returns one finalized transcript after Stop.
- **In-memory client retry buffer:** Clients keep the captured utterance in memory until transcription succeeds or is dismissed so interrupted dictations can be retried without re-speaking.
- **Dynamic model catalog:** The server reports every installed model supported by its active backend and enabled by the server owner; paired apps choose from that list.
- **Plain disk archive:** Every completed dictation saves its WAV audio and transcript in an ordinary directory on the server until the owner deletes them manually.
- **Speech recognition first:** Focuses on reliable, low-latency ASR before adding remote post-processing.

### Deferred past v1
- Public internet access, TLS/mTLS termination, reverse-proxy setup, and multi-user tenancy.
- Live partial/streaming text insertion into target apps.
- Server-side transcript cleanup, Dictionary sync, and Snippets sync.
- macOS server backend.

---

## 2. System Architecture

```text
+---------------------------+        +---------------------------+
|   Shruti Windows (WinUI)  |        |  Shruti Android (App+IME) |
|  WASAPI -> PCM16 16 kHz   |        | AudioRecord -> PCM16 16k  |
|  Focus / Insert / History |        |  IME commit / focus guard |
|  In-memory retry buffer   |        |  In-memory retry buffer   |
+-------------+-------------+        +-------------+-------------+
              |                                    |
              +------ HTTP + WebSocket (LAN) ------+
                                 |
                                 v
+----------------------------------------------------------------+
|               shruti-speech-server (Python 3.11+)              |
|                                                                |
|  CLI & Config      Pairing & Tokens       Model Registry       |
|  Session Manager   Disk Archive (WAV+TXT) Backend Adapter      |
+----------------------------------------------------------------+
                                 |
              +------------------+------------------+
              v                                     v
   whisper.cpp backend                    HailoRT backend (opt-in)
   (Linux / Windows CPU;                  (Raspberry Pi 5 +
    optional GPU later)                    AI HAT+ 2, verified)
```

**Boundary principle:** Capture, focus tracking, target-app text insertion, local fallback, and client-side privacy/settings stay on the Windows or Android device. The server is responsible for model residency, speech recognition, and optional owner-managed recording storage.

---

## 3. Pairing & Authentication

1. The owner starts the server on a LAN host (for example, `shruti-speech-server serve --host 0.0.0.0 --port 8765 --data-dir ./data`).
2. The owner generates or views a short-lived, single-use pairing code via the CLI (e.g., `shruti-speech-server pair`).
3. The Windows or Android client sends `POST /v1/pair` with the server address and pairing code:

```json
{
  "pairingCode": "482-915",
  "deviceName": "Divyang's Laptop",
  "platform": "windows"
}
```

4. On success (`200 OK`), the server invalidates the pairing code, stores a hashed device token on disk, and returns:

```json
{
  "protocolVersion": 1,
  "serverName": "home-speech-server",
  "deviceId": "dev_01J...",
  "token": "shruti_lan_..."
}
```

5. Clients persist the server base URL and token securely (DPAPI on Windows; Android Keystore / EncryptedSharedPreferences on Android) and send `Authorization: Bearer <token>` on all subsequent HTTP and WebSocket requests.
6. The owner can list and revoke paired devices at any time through the CLI (`shruti-speech-server devices list` / `revoke <deviceId>`).
7. Pairing attempts are rate-limited and codes expire after a short TTL (default 5 minutes).

---

## 4. HTTP & WebSocket Protocol (v1)

### `GET /v1/health`
Unauthenticated liveness check for connection testing during setup.

```json
{
  "status": "ok",
  "protocolVersion": 1,
  "serverName": "home-speech-server"
}
```

### `GET /v1/models` *(Authenticated)*
Returns every installed model supported by the active backend that the owner has enabled.

```json
{
  "models": [
    {
      "id": "whisper-large-v3-turbo-q5_0",
      "displayName": "Whisper large-v3-turbo (Q5_0)",
      "backend": "whisper.cpp",
      "languages": ["auto", "en", "hi"],
      "supportsInitialPrompt": true,
      "loaded": true
    }
  ]
}
```

### `WS /v1/dictation` *(Authenticated)*

One WebSocket connection handles one dictation session (or sequential sessions cleanly delimited by `sessionId`).

1. **Client → Server (`start`, JSON text frame):**
```json
{
  "type": "start",
  "sessionId": "550e8400-e29b-41d4-a716-446655440000",
  "modelId": "whisper-large-v3-turbo-q5_0",
  "language": "auto",
  "audio": {
    "encoding": "pcm_s16le",
    "sampleRate": 16000,
    "channels": 1
  },
  "hints": {
    "vocabulary": ["Shruti", "WinUI", "WASAPI"]
  }
}
```
2. **Server → Client (`ready`, JSON text frame):**
```json
{
  "type": "ready",
  "sessionId": "550e8400-e29b-41d4-a716-446655440000"
}
```
3. **Client → Server (audio chunks, binary frames):**
   - Raw little-endian 16-bit signed PCM (`16 kHz`, mono, ~100 ms / 3,200 bytes per frame; 32 KB/s).
   - Clients buffer the same PCM bytes in memory while streaming so a transient drop can be retried cleanly.
4. **Client → Server (`stop` or `cancel`, JSON text frame):**
   - `{"type": "stop", "sessionId": "..."}` signals end of utterance and requests final transcription.
   - `{"type": "cancel", "sessionId": "..."}` aborts the session; the server discards buffered audio and does not archive it.
5. **Server → Client (`result` or `error`, JSON text frame):**

```json
{
  "type": "result",
  "sessionId": "550e8400-e29b-41d4-a716-446655440000",
  "text": "Send the report before Friday.",
  "modelId": "whisper-large-v3-turbo-q5_0",
  "audioDurationMs": 2450,
  "timingsMs": {
    "queue": 4,
    "transcribe": 380,
    "total": 392
  },
  "recordingId": "20261214T172500Z_550e8400"
}
```

Error payload:
```json
{
  "type": "error",
  "sessionId": "550e8400-e29b-41d4-a716-446655440000",
  "code": "model_unavailable",
  "message": "Requested model is not enabled on this server.",
  "retryable": false
}
```

Standard error codes: `unauthorized`, `invalid_audio_format`, `model_unavailable`, `server_busy`, `audio_too_long`, `transcription_failed`, `internal_error`.

---

## 5. Backends

### `whisper.cpp` (Primary — Generic Linux & Windows)
- Runs CPU inference first for broad portability, with optional GPU acceleration (CUDA / Vulkan) when configured on the host.
- Supports `initialPrompt` / vocabulary hints and multilingual models consistent with the Windows desktop app.
- Keeps the active model resident in memory between utterances to minimize stop-to-insert latency.

### HailoRT (Raspberry Pi 5 + AI HAT+ 2)
- Requires verified acceleration on Hailo-10H (AI HAT+ 2) via HailoRT; not a fallback CPU path.
- Must declare backend capabilities accurately via `GET /v1/models` (for example, `supportsInitialPrompt: false` unless verified in the installed HailoRT speech API, and only models present in the host's compiled HEF catalog).
- Must enforce single-active-request serialization cleanly and surface `server_busy` (`retryable: true`) when queue capacity is exceeded.

---

## 6. Server Disk Storage

Every completed dictation writes two files into an ordinary directory configured by `--data-dir`:

```text
<data-dir>/
  config.json
  devices.json
  recordings/
    2026-12-14/
      20261214T172500Z_550e8400.wav
      20261214T172500Z_550e8400.json
```

- **`.wav`**: 16 kHz mono 16-bit PCM WAV containing the exact audio received for the session.
- **`.json`**: session metadata (`recordingId`, `timestampUtc`, `deviceId`, `modelId`, `language`, `audioDurationMs`, `timingsMs`, `text`).
- **Retention:** Files remain on disk until the server owner deletes them manually. No silent background deletion runs in v1.
- **Cancelled / failed / empty sessions:** Not persisted to `recordings/`.

---

## 7. Client Integration Plan

### Windows (`src/`)
- Add a remote transcription provider (e.g., `Shruti.Transcription.RemoteServer`) implementing `ITranscriptionProvider` and `ITranscriptionSession` from `Shruti.Transcription.Abstractions`, alongside the existing `WhisperCpp`, `CrispAsr`, and `CloudApi` providers.
- Reuse the existing WASAPI capture pipeline (including push-to-talk immediate capture buffering), text insertion, History, Dictionary, Snippets, and optional local cleanup.
- Store the paired server URL and bearer token using Windows DPAPI (matching the existing `ICloudApiKeyStore` pattern).
- Keep an in-memory copy of the current utterance's PCM buffer so a failed or interrupted remote dictation can be retried or fallen back to a local model when configured.

### Android (`apps/android/`)
- Extract a small dictation-source interface alongside `OnDeviceDictation.kt` so `MainActivity.kt` and `DictationKeyboard.kt` can run against either Android's on-device `SpeechRecognizer` or a paired LAN `shruti-speech-server`.
- Capture 16 kHz mono PCM16 using `AudioRecord`, stream binary frames over WebSocket, and keep the active utterance in memory for retry if the connection drops.
- Add a pairing & model selection section in `MainActivity.kt` (server address, pairing code, test connection, model dropdown).
- Preserve `DictationKeyboard.kt`'s existing target-connection guard so delayed remote results are never committed into a different text field if the user switches focus or closes the keyboard.

---

## 8. Implementation Roadmap

1. **Phase 1 — Docs & protocol contract** *(current)*: Architecture, v1 LAN protocol, hardware research, and client integration contracts.
2. **Phase 2 — Python server core (`services/speech-server/`)**: CLI, pairing/token store, HTTP + WebSocket server, `whisper.cpp` backend, disk archive, automated test suite, Nx `test` target, and GitHub Actions CI job.
3. **Phase 3 — Windows client integration**: Remote server provider, DPAPI pairing storage, Settings pairing & model picker, and retry/fallback tests.
4. **Phase 4 — Android client integration**: `AudioRecord` + WebSocket dictation client, pairing UI, and IME retry/focus-guard handling.
5. **Phase 5 — Additional backends & post-processing**: Verified Raspberry Pi 5 + AI HAT+ 2 HailoRT backend, optional server-side transcript cleanup, and Dictionary/Snippets sync.
