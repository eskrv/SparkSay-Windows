# Windows batch-ASR verification

Local fixture suite (no model download):

```powershell
dotnet run --project verification/ModelSmoke/ModelSmoke.csproj -c Release --no-restore
```

Optional real speech suite downloads only to one uniquely named temporary verification directory; it validates the pinned files, decodes an official public test sample locally, then removes each test model and the directory in `finally`:

```powershell
dotnet run --project verification/ModelSmoke/ModelSmoke.csproj -c Release --no-restore -- whisper-tiny whisper-base whisper-small gigaam-v4-ctc-e2e parakeet-tdt-0.6b-v3-int8
```

On the Windows x64 development machine all three engine families produced “Ask not what your country can do for you. Ask what you can do for your country.” (GigaAM omitted the last punctuation mark). All five selectable batch models (Whisper Tiny, Base, Small, GigaAM, Parakeet) individually passed download hashes, load, final recognition and removal. Whisper Base and Small also transcribed the complete English sentence correctly.

The Russian check uses a 16 kHz mono PCM WAV generated locally by the built-in Windows SAPI Irina voice (no microphone and no cloud). Pass `--ru=C:\path\to\synthetic.wav` before model IDs; the suite checks Russian keyword stems. The English and Russian sample files contain no user recordings. Whisper Base, GigaAM v4, and Parakeet each passed the Russian fixture: «Это проверка локального распознавания речи. Программа работает без интернета.» GigaAM omitted only the final period. All temporary model files and the synthetic Russian WAV were removed.

The exact package versions were restored from NuGet.org. `dotnet nuget verify --all` passed NuGet.org repository signature validation for Whisper.net 1.9.1, Whisper.net.Runtime 1.9.1, org.k2fsa.sherpa.onnx 2.0.3, and org.k2fsa.sherpa.onnx.runtime.win-x64 2.0.3. `packages.lock.json` records SHA512 content hashes for direct and transitive packages; use locked restore to reproduce. These are project dependencies, not system-wide installers.

## Origins and licensing

* Whisper.net 1.9.1, MIT, source commit `98278acc38ae23590cdfa9859f78f089abae52a7`: https://github.com/sandrohanea/whisper.net/tree/98278acc38ae23590cdfa9859f78f089abae52a7 . This source revision's `whisper.cpp` submodule is `f24588a272ae8e23280d9c220536437164e6ed28` (MIT). Native runtime package is the matching 1.9.1 CPU package. Package source: https://www.nuget.org/packages/Whisper.net/1.9.1 and https://www.nuget.org/packages/Whisper.net.Runtime/1.9.1 .
* sherpa-onnx 2.0.3, Apache-2.0, package source revision `38016c6e0622e90bf417c35e8b47e0eb805af417`: https://github.com/k2-fsa/sherpa-onnx/tree/38016c6e0622e90bf417c35e8b47e0eb805af417 . Official NuGet packages: https://www.nuget.org/packages/org.k2fsa.sherpa.onnx/2.0.3 and https://www.nuget.org/packages/org.k2fsa.sherpa.onnx.runtime.win-x64/2.0.3 .
* Model origin, revision, hash, and size in `app/AdditionalModels.cs` match SparkSay Mac source at `97a1e65`. Whisper model licenses MIT; GigaAM v4 MIT; NVIDIA Parakeet TDT v3 CC BY 4.0, sherpa-onnx INT8 export modification. See existing THIRD-PARTY notices for attribution.
* Exact Windows native/transitive license notices must be retained and audited before public binary distribution, especially the packaged ONNX Runtime and whisper.cpp/ggml runtime dependencies. The current local testing does not constitute a complete distribution licensing audit.

No speech is transmitted to external services. Recording holds a bounded 16kHz mono PCM buffer in memory (up to 15 min); inference after recording uses CPU. GigaAM and Parakeet detect languages automatically; Whisper uses configured language or auto. Resource estimates are indicative, not guaranteed maxima. Large decoded segments are split around quiet points to avoid excessive memory use.
