# Hardware for a local dictation server

Research checked on 13 October 2026. Scope is one person using Shruti over a trusted local network. This note proposes experiments and hardware configurations. It does not report a server implementation or measured Raspberry Pi/GPU PC performance.

## Recommendation

Use a dedicated NVIDIA GPU PC if the goal is faster dictation and freedom to compare recognition and cleanup models. A Raspberry Pi 5 with AI HAT+ 2 can run a speech-to-text and small-LLM pipeline, but its supported model catalog and generation speed make it a less suitable first choice for Shruti. Treat it as an embedded-device experiment until the actual pipeline beats the laptop on held-out audio and stop-to-insert latency.

Before buying hardware, benchmark GPU cleanup on the laptop. Its Intel Core Ultra 9 285H, 32 GB RAM, and Intel Arc 140T were checked during this research. Shruti currently starts cleanup with four CPU threads and `--gpu-layers 0`. This leaves a useful experiment with Vulkan or SYCL, subject to model/operator support and packaged-runtime validation. Both are supported backends in [llama.cpp](https://github.com/ggml-org/llama.cpp). This is an experiment, not a promised speedup.

The existing [transcript-quality implementation note](../transcript-quality.md) records roughly 1.61 seconds for saved-raw cleanup and 2.39 seconds for tiny.en plus cleanup on 15 synthetic fixtures. Those measurements exclude parts of preparation and insertion. They cannot establish real dictation accuracy or predict another machine's performance.

## Raspberry Pi and AI attachments

The attachment's exact model matters. The original AI HAT+ has Hailo-8L or Hailo-8, with 13 or 26 TOPS at INT8, and no accelerated LLM support. AI HAT+ 2 has Hailo-10H, 40 TOPS at INT4, and 8 GB of dedicated memory. Raspberry Pi describes support for LLMs up to roughly six billion parameters, but parameter count alone does not establish compatibility. [Raspberry Pi AI HAT documentation](https://www.raspberrypi.com/documentation/accessories/ai-hat-plus.html)

The older HAT is not restricted to vision. Hailo's low-level speech application supports Whisper tiny and base on Hailo-8/8L, with tiny.en additionally supported on Hailo-10H. [Hailo speech recognition application](https://github.com/hailo-ai/hailo-apps/blob/main/hailo_apps/python/standalone_apps/speech_recognition/README.md)

Hailo-10H's GenAI catalog also lists Whisper Small, sourced from the multilingual OpenAI model. Available text LLMs include Qwen2.5-1.5B-Instruct, Qwen3-1.7B-Instruct, and Llama3.2-1B-Instruct. The published catalog inspected here does not list Shruti's Qwen3.5-2B or Whisper large-v3-turbo. Its model-specific runtime compatibility requirements need checking before installation. [Hailo GenAI model catalog](https://github.com/hailo-ai/hailo_model_zoo_genai/blob/main/docs/MODELS.rst), [Whisper Small model source](https://huggingface.co/openai/whisper-small)

Hailo-Ollama runs compiled HEF models, not GGUF files. Its documented API cannot upload arbitrary custom models. Sharing one Hailo device between Whisper and an LLM is supported through a shared VDevice group, but multiple simultaneous LLM/VLM models are unsupported. The server documents one active connection and one pending request. These limits make it a personal service, rather than a general concurrent inference server. [Hailo-Ollama usage](https://github.com/hailo-ai/hailo_model_zoo_genai/blob/main/docs/USAGE.rst)

Shruti needs valid structured edit proposals. Hailo's LLM API supports JSON input messages and tools, which does not imply constrained JSON output. I did not find a documented output JSON Schema or grammar option in the inspected headers. The Hailo-Ollama request DTO exposes a string `format`, but the inspected controller does not forward it to generation. This leaves a compatibility gate for Shruti's current schema-constrained cleanup. [LLM API header](https://github.com/hailo-ai/hailort/blob/master/hailort/libhailort/include/hailo/genai/llm/llm.hpp), [request DTOs](https://github.com/hailo-ai/hailo_model_zoo_genai/blob/main/src/library/dto/DTOs.hpp), [controller implementation](https://github.com/hailo-ai/hailo_model_zoo_genai/blob/main/src/library/controller/controller.cpp)

The inspected speech generation parameters expose language, task, and repetition penalty. They do not expose a Whisper initial prompt. Vocabulary-hint support therefore needs separate validation rather than assuming the current whisper.cpp adapter can be reused. [Speech2Text API header](https://github.com/hailo-ai/hailort/blob/master/hailort/libhailort/include/hailo/genai/speech2text/speech2text.hpp)

## Why TOPS does not answer the latency question

Hailo's published table gives Qwen2.5-1.5B a 5.17-second load time, 0.37-second time to first token, and 7.35 generated tokens per second. Qwen3-1.7B is listed at 6.75 seconds, 0.62 seconds, and 4.78 tokens per second. These are vendor measurements with incomplete conditions for this workload. [Hailo GenAI performance table](https://github.com/hailo-ai/hailo_model_zoo_genai/blob/main/docs/MODELS.rst)

As a simple extrapolation, 100 output tokens at 7.35 tokens per second take about 13.6 seconds of generation alone. This is not a measured Shruti latency. It explains why a fast first token may still produce a slow JSON edit response. Keep models loaded, generate short edit proposals, and measure completion time.

Hailo's own explanation says AI HAT+ 2 is strongest at encoders, prefill, and short outputs rather than long token-by-token generation. A cited 96-token prefill example gives Qwen2.5-1.5B a 320 ms first-token time on Hailo-10H versus 2039 ms on Pi CPU. That comparison is against a Pi CPU, not this laptop or a discrete GPU PC. [Hailo explanation published by Raspberry Pi](https://www.raspberrypi.com/news/when-and-why-you-might-need-the-raspberry-pi-ai-hat-plus-2/)

For an experiment, use a Pi 5 with 8 GB host RAM, AI HAT+ 2, Active Cooler, supplied HAT heatsink, good storage, suitable case, and wired Ethernet. The HAT occupies the external PCIe connection, so choose storage and mechanical accessories accordingly. Raspberry Pi recommends a 5 V/5 A supply. The official HAT product page currently lists $200 for the attachment alone, before Pi, accessories, shipping, and local taxes. This is not an Indian retail quote. [Pi 5 specifications](https://www.raspberrypi.com/products/raspberry-pi-5/), [HAT product page](https://www.raspberrypi.com/products/ai-hat-plus-2/), [27 W power supply](https://www.raspberrypi.com/products/27w-power-supply/)

Current official setup uses 64-bit Raspberry Pi OS Trixie and `hailo-h10-all` for HAT+ 2. It is a separate runtime integration, not a Windows Shruti package moved to a Pi. [Raspberry Pi AI software setup](https://www.raspberrypi.com/documentation/computers/ai.html)

## Dedicated PC configurations

These configurations are engineering recommendations for benchmarking, not tested throughput guarantees or price quotes.

| Component | Balanced personal server | Faster personal server |
| --- | --- | --- |
| GPU | NVIDIA RTX 5060 Ti, 16 GB version | NVIDIA RTX 5070 Ti, 16 GB |
| CPU | Ryzen 5 9600X or comparable modern 6 to 8 core CPU | Comparable modern 6 to 8 core CPU |
| System memory | 32 GB DDR5 | 32 to 64 GB DDR5 |
| Storage | 1 TB NVMe SSD | 1 TB NVMe SSD |
| Power supply | Quality 650 W unit | Quality 750 W unit |
| Network | Gigabit Ethernet | Gigabit Ethernet |
| Operating system | Ubuntu LTS or Windows | Ubuntu LTS or Windows |

The 5060 Ti has both 8 GB and 16 GB versions. Choose 16 GB for model experiments and simultaneous ASR/cleanup memory headroom. NVIDIA lists 180 W graphics power and a 600 W required system supply for its reference configuration. The 5070 Ti has 16 GB memory, 300 W graphics power, and a 750 W recommended system supply. Check the selected card manufacturer's power and connector requirements. [RTX 5060 family specifications](https://www.nvidia.com/en-us/geforce/graphics-cards/50-series/rtx-5060-family/), [RTX 5070 family specifications](https://www.nvidia.com/en-us/geforce/graphics-cards/50-series/rtx-5070-family/)

The intended starting workload is Whisper turbo plus a quantized 2B to 4B cleanup model with short context. Sixteen GB should provide useful headroom, but verify actual combined allocations. Weights alone omit KV caches, compute buffers, audio buffers, and backend overhead. Larger 8B or 9B experiments may fit with suitable quantization and context limits; do not promise residency or concurrency before measuring. A 24 GB or larger GPU becomes useful if the winning model needs that capacity or multiple users require it.

NVIDIA is the simpler initial choice because both [whisper.cpp](https://github.com/ggml-org/whisper.cpp) and [llama.cpp](https://github.com/ggml-org/llama.cpp) have CUDA backends. Start with the existing runtimes. Optionally compare [faster-whisper](https://github.com/SYSTRAN/faster-whisper) afterward. Its published long-file and batched benchmarks do not predict short interactive dictation latency.

## Compare models before selecting hardware

Separate recognition errors from cleanup errors. Run the same saved raw transcripts through each cleanup candidate, including already-correct transcripts that should remain unchanged. Then compare ASR models using the same audio. Finally evaluate the full combinations.

Initial recognition candidates are `small.en`, `large-v3-turbo-q5_0`, and `large-v3` as a quality reference where resources allow. The supported whisper.cpp model list documents the available weights. [whisper.cpp model catalog](https://github.com/ggml-org/whisper.cpp/blob/master/models/README.md)

Initial cleanup candidates are deterministic cleanup alone, the existing Qwen3.5-2B Q4_K_M, Qwen3.5-4B with thinking disabled, and Qwen3-4B-Instruct-2507, which is explicitly a non-thinking model. These are candidates, not a ranking. [Qwen3.5-4B model card](https://huggingface.co/Qwen/Qwen3.5-4B), [Qwen3-4B-Instruct-2507 model card](https://huggingface.co/Qwen/Qwen3-4B-Instruct-2507)

For a different model family, consider Gemma 4 E2B-it after checking runtime, chat template, and schema support. E2B is 2.3B effective parameters with 5.1B total including embeddings. It must not be budgeted like an ordinary dense 2B model. Use text-only input for this task. [Gemma 4 E2B-it model card](https://huggingface.co/google/gemma-4-E2B-it)

Collect 50 to 100 consented real personal recordings. Include Indian English, names, technical terms, numbers, negation, self-corrections, short utterances, and noise. Keep prompt-tuning and held-out recordings separate. Record raw word error rate, name accuracy, meaning changes, protected-token changes, false deletions, formatting, and fallback rate. Inspect rejected proposals as well as accepted edits. Prefer fewer harmful changes over a more polished sentence.

Use comparable quantization, sampling, context, and output limits for the first comparison. Tune the finalists afterward. Record cold and warm latency separately, with p50 and p95 stop-to-insert time. Split that time into upload, queue, ASR, prompt prefill, generation, validation, joining, and insertion. The current cleanup runtime disables prompt caching. Any static-prefix optimization must avoid retaining prior dictation data.

## Proposed LAN architecture

```text
Laptop captures focus, bounded cursor context, and audio
    -> optional authenticated LAN stream
Server keeps recognition and cleanup models loaded
    -> ASR final result
    -> constrained cleanup edit proposals
Laptop validates edits, joins at the cursor, and inserts
    -> preserve raw result and local fallback
```

Keep Windows focus capture, keyboard insertion, dictionary persistence, and final validation on the laptop. Send only scoped vocabulary hints and the minimum required context. The server should keep dictation data in memory for the request and avoid transcript logging. Server mode must be opt-in and describe processing on a trusted local network.

Stream audio while the person speaks so recognition can overlap capture. Cleanup still depends on the recognized text. Streaming transport does not mean inserting unstable partial words into the target. At 16 kHz mono PCM16, audio is 32 KB per second, roughly 1.92 MB per minute. Bandwidth should be modest on a good LAN, but Wi-Fi round trips, upload completion, and queue delay still need measurement.

For one user, begin with one GPU and both models loaded. Confirm combined memory use under the intended utterance length and context limits. Retain raw text if cleanup fails. On network failure, use the existing local route when available. No end-to-end response-time claim is justified until the installed client and server pass the held-out benchmark.
