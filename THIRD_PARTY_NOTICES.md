# Third-party notices

LlamaShepherd's own source code is licensed under the MIT license in LICENSE.
The .deb and .rpm packages (self-contained, linux-x64) also redistribute the third-party components below. These components keep their own
licenses, and the full license texts are in `licenses/`. Listing them here does not relicense them or imply endorsement.

## Redistributed libraries (self-contained, linux-x64)

| Component | Source | License / local copy |
| --- | --- | --- |
| .NET runtime 10.0.15 (only in self-contained builds) and Microsoft.Extensions.DependencyInjection, Microsoft.Extensions.DependencyInjection.Abstractions 10.0.14 | https://github.com/dotnet/runtime | MIT: licenses/dotnet-runtime-MIT.txt; upstream component notices: licenses/dotnet-runtime-THIRD-PARTY-NOTICES.txt |
| Avalonia 12.1.4 (Avalonia, Avalonia.Desktop, Avalonia.Fonts.Inter, Avalonia.FreeDesktop, Avalonia.FreeDesktop.AtSpi, Avalonia.HarfBuzz, Avalonia.Native, Avalonia.Remote.Protocol, Avalonia.Skia, Avalonia.Win32, Avalonia.X11) and Avalonia.Themes.Fluent 12.1.3 | https://github.com/AvaloniaUI/Avalonia | MIT: licenses/Avalonia-MIT.txt; upstream component notices: licenses/Avalonia-NOTICE.txt |
| Inter fonts 3.19 (embedded in Avalonia.Fonts.Inter) | https://github.com/rsms/inter | OFL-1.1: licenses/Inter-OFL-1.1.txt; applies to the font, separately from Avalonia's MIT wrapper |
| SkiaSharp 3.119.4, HarfBuzzSharp 8.3.1.3 (with SkiaSharp.NativeAssets.Linux, HarfBuzzSharp.NativeAssets.Linux: the native Skia and HarfBuzz libraries) | https://github.com/mono/SkiaSharp | MIT: licenses/SkiaSharp-MIT.txt; upstream component notices (Skia, HarfBuzz, FreeType, libpng, …): licenses/SkiaSharp-THIRD-PARTY-NOTICES.txt |
| Wuffs (inside the native Skia library, not in its upstream notices; Copyright The Wuffs Authors) | https://github.com/google/wuffs | Apache-2.0 (chosen where upstream offers Apache-2.0 OR MIT): licenses/Apache-2.0.txt |
| Vulkan Memory Allocator (inside the native Skia library, not in its upstream notices) | https://github.com/GPUOpen-LibrariesAndSDKs/VulkanMemoryAllocator | MIT: licenses/VulkanMemoryAllocator-MIT.txt |
| CommunityToolkit.Mvvm 8.4.2 | https://github.com/CommunityToolkit/dotnet | MIT: licenses/CommunityToolkit-MIT.txt; upstream component notices: licenses/CommunityToolkit-THIRD-PARTY-NOTICES.txt |
| KD.Avalonia.Rice 26.11.1 | https://www.nuget.org/packages/KD.Avalonia.Rice | MIT: licenses/KD.Avalonia.Rice-MIT.txt; color palettes: see below |
| Material.Icons, Material.Icons.Avalonia 3.0.2 (library code) | https://github.com/SKProCH/Material.Icons | MIT: licenses/Material.Icons-MIT.txt |
| Material Design Icons (icon paths embedded in Material.Icons) | https://github.com/Templarian/MaterialDesign | Pictogrammers Free License: licenses/Pictogrammers-LICENSE.txt; icons Apache-2.0: licenses/Apache-2.0.txt |
| MicroCom.Runtime 0.11.6 | https://github.com/kekekeks/MicroCom | MIT: licenses/MicroCom-MIT.txt |
| Tmds.DBus.Protocol 0.94.1 | https://github.com/tmds/Tmds.DBus | MIT: licenses/Tmds.DBus-MIT.txt |

### Color palettes in KD.Avalonia.Rice

The themes of KD.Avalonia.Rice draw on these color schemes:

| Palette | Source | License / local copy |
| --- | --- | --- |
| Nord (Sven Greb) | https://github.com/nordtheme/nord | MIT: licenses/Nord-MIT.txt |
| Solarized (Ethan Schoonover) | https://github.com/altercation/solarized | MIT: licenses/Solarized-MIT.txt |
| Dracula (Dracula Theme) | https://github.com/dracula/dracula-theme | MIT: licenses/Dracula-MIT.txt |
| Gruvbox (morhetz) | https://github.com/morhetz/gruvbox | MIT: licenses/Gruvbox-MIT.txt |
| Catppuccin | https://github.com/catppuccin/palette | MIT: licenses/Catppuccin-MIT.txt |

Theme names identify the inspiration of a palette. LlamaShepherd is not affiliated with or endorsed by the projects and
products named in its user interface or documentation (Linux distributions, color schemes, llama.cpp, .NET and others).
Names and trademarks belong to their owners.

## Not redistributed

- llama.cpp is not part of LlamaShepherd: the application downloads its source from
  https://github.com/ggml-org/llama.cpp and builds it on the user's machine, under its own (MIT) license.
- System libraries (fontconfig, OpenSSL, ICU, X11, …) and tools (`git`, `cmake`, `setpriv`, …) come from the distribution.
- Used only to build or test LlamaShepherd: Nerdbank.GitVersioning (with the nbgv tool), nfpm, Avalonia.BuildServices, Microsoft.NET.Test.Sdk, Microsoft.CodeCoverage,
  Microsoft.TestPlatform.ObjectModel, Microsoft.TestPlatform.TestHost, and xunit with its runner and analyzers.
- Native packages for other systems, referenced but not in the Linux output: Avalonia.Angle.Windows.Natives,
  SkiaSharp.NativeAssets.Win32, SkiaSharp.NativeAssets.macOS, SkiaSharp.NativeAssets.WebAssembly,
  HarfBuzzSharp.NativeAssets.Win32, HarfBuzzSharp.NativeAssets.macOS, HarfBuzzSharp.NativeAssets.WebAssembly.

## Maintenance

When you add copied code or assets, or change the dependencies, record the source, version,
author and license here, and update the license copies in `licenses/`. Before a release, check
the publish output (`dotnet publish -r linux-x64 --self-contained`) for new native libraries.
