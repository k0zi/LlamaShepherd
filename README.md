![LlamaShepherd — a C# shepherd leading four llamas on individual lead ropes](docs/assets/readme-header.png)

# LlamaShepherd

Desktop application (Avalonia, Linux) that starts [llama.cpp](https://github.com/ggml-org/llama.cpp) servers and shows
beforehand whether a model fits into the memory of the selected graphics cards, and how large its context can be.

- Choose the model (GGUF directories are scanned), the graphics cards (one, or several with an automatic or manual
  split) and the settings; they are remembered per model.
- Estimate per device: model, context, compute buffers and extras, against the memory that is free now.
- Largest context that fits, also per KV cache type; a suggestion (`--n-gpu-layers`, `--n-cpu-moe`) when a model does
  not fit entirely.
- Several servers at the same time, with log, real memory use and a free port for each.
- Downloads llama.cpp from git, finds updates (at most once a day at the start, or with a button) and builds it.
- Can serve a model with [radiance](https://codeberg.org/StillDeadcode/radiance) (AMD GPUs, ROCm/HIP) instead, chosen
  per model; radiance is downloaded, updated and built the same way.
- English and Hungarian user interface; light and dark themes.

## Build and run

Needs the .NET 10 SDK and util-linux (`setpriv`, `setsid`). Building llama.cpp needs `git`, `cmake`, `g++`, `make`,
`glslc`, and the Vulkan and SPIR-V headers.

```sh
dotnet run --project src/LlamaShepherd.App
dotnet test
```

The default model directory is `~/Develop/ai-models/coders`, the default llama.cpp directory `~/Develop/GitHub/llama.cpp`,
the default radiance directory `~/Develop/GitHub/radiance`; all can be changed in the settings. Settings are stored in `~/.config/llamashepherd/settings.json` (with the API keys,
therefore readable by the owner only).

## llama.cpp

The directory in the settings is a git clone of llama.cpp, an empty directory to download into, or a finished build. The
binaries of a clone are those in `build_vulkan/bin`.

- The build runs `build_vulkan.sh` of the clone. When there is none (it is not part of llama.cpp), it is written; an
  existing one is never changed. `CMAKE_BUILD_PARALLEL_LEVEL` is set, so that make uses more than one core.
- An update only moves the checked out branch forward to its remote branch. With changed files, own commits or a branch
  without a remote one, nothing is touched, and the reason is shown.
- While a build runs, its binaries are not used for servers or estimates; a build does not start while they run.
- The build is made in place. When it fails or is cancelled, the binaries may be incomplete; the settings tell so.

## radiance

[radiance](https://codeberg.org/StillDeadcode/radiance) is a separate inference server for AMD GPUs, not a llama.cpp
fork. The engine is chosen per model on the launch page; the settings of radiance have a directory of their own, which
is handled like that of llama.cpp (download, daily search for updates, fast-forward update, build).

- The build runs `build_radiance.sh` of the clone (written when there is none):
  `cmake -S . -B build -G Ninja -DCMAKE_BUILD_TYPE=Release` and `cmake --build build`. It needs `cmake`, `ninja` and
  ROCm (`hipcc`). The binaries are those in `build/bin`, the plugins in `build/radiance_home` (`RADIANCE_HOME`).
- radiance has no `--version`; the commit of the last successful build is kept in `build/.llamashepherd-commit`, so an
  outdated build is recognized as with llama.cpp.
- radiance takes its settings from a YAML file only. It is written for each start to
  `$XDG_RUNTIME_DIR/llamashepherd/radiance-<port>.yaml` (readable by the owner only; the API key is passed in
  `RADIANCE_API_KEY`). Context, parallel sequences, batch size, KV cache type (`q8_0` → `i8`, `q5_*` → `i6r`,
  `q4_*` → `i4r`, else `bf16`), sampling, host and port are taken over; the options that only llama.cpp knows are
  disabled. More keys of the model can be given as YAML.
- The selected GPUs become `cards` (HIP order, read from the KFD topology by PCI address) and `tp`, which radiance
  allows for 1, 2, 3, 4 or 8 cards. The reserves of the settings become `gpu-headroom-mib` and `host-headroom-mib`.
- radiance serves a GGUF directly only with F32/F16/BF16 tensors. A quantized GGUF is converted with `rad-convert` into
  a `.rad` container at its first start (the instance shows "converting the model" and the log); the result is kept in
  `~/.cache/llamashepherd/radiance` and used again until the GGUF changes. The settings show the size of this cache
  and can delete it.
- There is no memory estimate for radiance: it plans its memory itself.

## How the estimate works

The numbers come from `llama-fit-params --fit-print on` of the same llama.cpp build, which computes the memory without
allocating it. Two measurements give the cost of the context, the result is verified with another one. What this tool
does not see is added: the layers and context of MTP, a draft model, the multimodal projector and the prompt cache.
These parts are estimates on the safe side.

The free memory is asked from llama.cpp once, and from the driver (sysfs) afterwards.
A reserve is kept free on each device (settings). An integrated GPU shares one budget with the system memory.
`GGML_VK_VISIBLE_DEVICES` and `LLAMA_ARG_*` of the environment are not passed on: they would change the devices and
options behind the back of the application.

## Limits

- The output of `llama-fit-params` depends on the llama.cpp build (made with 9765). When it cannot be read, the verdict
  is "unknown", never "fits".
- The memory of MTP and projectors is approximated.
- AMD and Vulkan are tested; the real memory use comes from `/proc/<pid>/fdinfo`.
- Servers end with the application; it asks before it closes.

## Structure

| Project | Content |
|---|---|
| `src/LlamaShepherd.Core` | GGUF reader, model catalog, devices, command line, estimate, processes; no UI |
| `src/LlamaShepherd.App` | Avalonia application with KD.Avalonia.Rice |
| `tests/LlamaShepherd.Core.Tests` | xunit tests; those with the real llama.cpp are skipped when it is not installed |

## Linux packages

`packaging/build-packages.sh` runs the tests and builds self-contained `.deb` and `.rpm` packages (x86_64) into
`artifacts/packages/`; nfpm is downloaded when it is not installed. Options: `--skip-tests`, `--no-bump`, and `deb` or
`rpm` for only one of them.

```sh
packaging/install.sh              # builds the package for this distribution, installs it with apt, dnf or zypper
packaging/install.sh --no-build   # installs the package built last
packaging/install.sh --uninstall
```

The application goes to `/usr/lib/llamashepherd`, the launcher is `/usr/bin/llamashepherd`. The tools to build llama.cpp
are recommended, not required, dependencies.

The version comes from [Nerdbank.GitVersioning](https://github.com/dotnet/Nerdbank.GitVersioning): year and month of
`version.json`, and the number of commits since that changed, that commit included (26.12.1, 26.12.2, …). When the month
changes, the build script updates `version.json`; commit that change. Builds outside `main` and `v*` tags are marked
`~g<commit>`.

## Releases

Every push to `main` and every pull request builds, tests and uploads the packages as a workflow artifact
(`.github/workflows/build_n_publish.yml`). A GitHub release `v<version>` with the `.deb` and `.rpm` attached is created by
any of these:

- **Tag push**: `dotnet nbgv tag` (tags the current commit as `v<its version>`), then `git push origin v<version>`.
- **github.com**: *Releases → Draft a new release* with the new tag `v<version>` on `main`; the workflow only attaches the
  packages to it.
- **Manual run**: *Actions → Build and publish → Run workflow* with `publish` ticked; it tags the built commit and creates
  the release.

The tag must be the version that Nerdbank.GitVersioning computes for the commit (`dotnet nbgv get-version`). CI does not
change `version.json`, it only warns when the month is outdated.

## License

LlamaShepherd is licensed under the [MIT license](LICENSE). Published builds also redistribute third-party components
(.NET runtime, Avalonia, SkiaSharp, the Inter font, icons, …) under their own licenses; see
[THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md) and the `licenses/` directory. `dotnet publish` puts these files next to
the binaries, the packages install them to `/usr/share/doc/llamashepherd/` (deb) and `/usr/share/licenses/llamashepherd/`
(rpm).
