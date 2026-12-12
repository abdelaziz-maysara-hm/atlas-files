# Third-party licenses

Atlas Files itself is MIT. See `LICENSE`. The pieces below are not part of that grant.

## SharpCompress 0.50.12

- Copyright © Adam Hathcock and contributors
- License: MIT
- https://www.nuget.org/packages/SharpCompress/0.50.12
- https://github.com/adamhathcock/sharpcompress

Used to create ZIP, TAR, GZIP, and BZIP2 archives and to read ZIP, TAR, GZIP, BZIP2, 7Z, and RAR. Atlas Files does not create RAR archives and does not link 7-Zip or any other native compression binary. SharpCompress is pure managed code. Its NuGet package is published under the MIT license expression. Portions it vendors (including a Bouncy Castle C# subset, managed LZMA, XZ.NET, and ZstdSharp) are distributed inside that MIT package.

## CommunityToolkit.Mvvm 8.4.0

- Copyright © .NET Foundation and Contributors
- MIT
- https://www.nuget.org/packages/CommunityToolkit.Mvvm

Used by the WPF app for commands and observable properties. Not used by the testable core engines.

## xUnit and the test SDK

Used only by `tests/AtlasFiles.Tests`, not shipped in `AtlasFiles.exe`.

- xUnit — Apache-2.0, Copyright © .NET Foundation and contributors — https://github.com/xunit/xunit
- Microsoft.NET.Test.Sdk — MIT, Copyright © Microsoft

## .NET 10

The runtime distributed inside the self-contained Windows publish is covered by the .NET license (MIT), including `System.IO.Compression`, `System.Security.Cryptography`, and the WPF assemblies. https://github.com/dotnet/runtime

Windows APIs called by P/Invoke (NTFS USN journal, Restart Manager, and the shell Recycle Bin) are part of Windows. They are not linked as a third-party library.
