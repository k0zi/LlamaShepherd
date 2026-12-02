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
- English and Hungarian user interface; light and dark themes.

## Build and run

Needs the .NET 10 SDK and util-linux (`setpriv`, `setsid`). Building llama.cpp needs `git`, `cmake`, `g++`, `make`,
`glslc`, and the Vulkan and SPIR-V headers.

```sh
dotnet run --project src/LlamaShepherd.App
dotnet test
```

The default model directory is `~/Develop/ai-models/coders`, the default llama.cpp directory `~/Develop/GitHub/llama.cpp`;
both can be changed in the settings. Settings are stored in `~/.config/llamashepherd/settings.json` (with the API keys,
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
