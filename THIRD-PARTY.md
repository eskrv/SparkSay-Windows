# Windows third-party notices

* TinyASR pinned source and downloadable model: https://github.com/dkaraush/tinyasr/tree/5144cc9dc6251fc6f451d59f3431e1664ab07fc3 — GPL-3.0-or-later. Exact source, license and build configuration in vendor/tinyasr. Model weights ship in the download archive (app/models) and are verified by SHA-256 before use. TinyASR upstream documents YODAS v3 (CC BY 3.0), https://huggingface.co/datasets/espnet/yodas3.
* Silero VAD v6.3 (MIT), https://github.com/snakers4/silero-vad/tree/v6.3. License included.
* NAudio 2.2.1 (MIT), https://github.com/naudio/NAudio; exact NuGet package versions/hashes in app/packages.lock.json.
* Whisper.net 1.9.1 (MIT) https://github.com/sandrohanea/whisper.net/tree/98278acc38ae23590cdfa9859f78f089abae52a7; native whisper.cpp submodule f24588a272ae8e23280d9c220536437164e6ed28 (MIT), https://github.com/ggml-org/whisper.cpp/tree/f24588a272ae8e23280d9c220536437164e6ed28. Model artifacts https://huggingface.co/ggerganov/whisper.cpp/tree/80da2d8bfee42b0e836fc3a9890373e5defc00a6 (MIT).
* sherpa-onnx 2.0.3 (Apache-2.0) source and corresponding build: https://github.com/k2-fsa/sherpa-onnx/tree/38016c6e0622e90bf417c35e8b47e0eb805af417. Windows x64 NuGet runtime 2.0.3. ONNX Runtime notices included; verify exact Windows native dependency versions and corresponding source before external binary distribution.
* GigaAM v4 (MIT), https://huggingface.co/ai-sage/GigaAM-v4. Verified conversion https://huggingface.co/ai-babai/gigaam-v4-onnx/tree/d39e2a200f596315acef7003d246b65a73e9a327/ctc-e2e.
* NVIDIA Parakeet TDT 0.6B v3 (CC BY 4.0) https://huggingface.co/nvidia/parakeet-tdt-0.6b-v3; INT8 converted by sherpa-onnx, https://huggingface.co/csukuangfj/sherpa-onnx-nemo-parakeet-tdt-0.6b-v3-int8/tree/ed5d745623472f97cfc2e6c2916ee248798fc5a8. NVIDIA does not endorse SparkSay.
* .NET 10.0.15 Windows runtime and Microsoft.Extensions.AI.Abstractions 10.2.0 (MIT), source revisions in NuGet package metadata. License notices included.
* No Dictator source is included. Visual implementations are independently implemented in WPF, referring to SparkSay's own macOS version. No network transmission of recognized speech or audio.
* Before any public binary release, verify full corresponding-source obligations and exact native/transitive license notices. This local project is not a public release.
