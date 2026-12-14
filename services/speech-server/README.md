# Shruti speech server

This directory holds the Python package setup and design documentation for the self-hosted speech server. The build produces a wheel for packaging validation. The CLI, endpoints, and inference backends are upcoming implementation work.

## Documentation

- [Architecture & Protocol (v1)](docs/architecture-and-protocol.md) — pairing flow, HTTP/WebSocket protocol, backends, disk storage, client integration (Windows & Android), and implementation roadmap.
- [Hardware for a local dictation server](../../docs/research/local-dictation-server-hardware.md) — Raspberry Pi 5 + AI HAT+ 2 vs. dedicated NVIDIA GPU PC analysis, model candidates, and benchmarking plan.

## Build

With Python 3.11 or later and pip installed, run these commands from the repository root:

```sh
npm ci
npx nx run speech-server:build
```

The wheel lands in `artifacts/speech-server/`.

## Version 1 plan

- Users run a command-line server on a trusted LAN. Pair the Windows or Android app by entering the server address and a pairing code. Version 1 uses plain LAN transport. Internet access and encryption come later.
- The app sends audio over WebSocket as the user speaks. The server returns one final transcript after Stop. The app keeps a temporary copy in memory so the user can retry an interrupted dictation.
- The server reports every installed model that its backend supports and its owner has enabled. Paired apps choose from that list.
- Raspberry Pi 5 support requires verified acceleration on AI HAT+ 2 through HailoRT. Generic Linux and Windows use a CPU backend through `whisper.cpp`. macOS support comes later.
- Save the WAV and transcript for every completed dictation in an ordinary directory on the server. The owner deletes those files manually. They stay on disk until then.
- Speech recognition comes first. Transcript cleanup, dictionary, and snippets follow.
