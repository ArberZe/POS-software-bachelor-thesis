# Third-party notices — ThesisPOS

## Local invoice reading

- Tesseract .NET wrapper 5.2.0: Apache-2.0, https://github.com/charlesw/tesseract. Includes native Tesseract/Leptonica components and their upstream notices in the NuGet distribution.
- PDFtoImage 6.1.0: MIT, https://github.com/sungaila/PDFtoImage. Uses PDFium (BSD-style) and SkiaSharp (MIT with native Skia notices); dependency versions are recorded in `packages.lock.json` and their notices in the NuGet distributions.
- PdfPig 0.1.16: Apache-2.0, https://github.com/UglyToad/PdfPig. Reads embedded PDF text and word positions before using OCR.
- Albanian and English OCR data: Apache-2.0, https://github.com/tesseract-ocr/tessdata_best/tree/e12c65a915945e4c28e237a9b52bc4a8f39a0cec. The models and upstream license are retained in `src/ThesisPos/Inventory/tessdata`.

## Existing dependencies

Dependencies are pinned in NuGet lock files. This inventory includes build-time dependencies as well as deployed runtime components. Package authors retain their respective rights. Package and .NET runtime license texts and notices are retained under docs/licenses. Supplemental upstream license provenance is recorded in docs/licenses/upstream-manifest.json.

| Package | Version | Declared license | Project / license reference |
|---|---|---|---|
| Google.Protobuf | 3.36.2 | BSD-3-Clause | https://github.com/protocolbuffers/protobuf |
| Grpc.Tools | 2.85.0 | Apache-2.0 | https://github.com/grpc/grpc |
| Humanizer.Core | 2.14.1 | MIT | https://github.com/Humanizr/Humanizer |
| Microsoft.Build.Framework | 18.0.2 | MIT | http://go.microsoft.com/fwlink/?LinkId=624683 |
| Microsoft.CodeAnalysis.Analyzers | 3.11.0 | MIT | https://github.com/dotnet/roslyn-analyzers |
| Microsoft.CodeAnalysis.CSharp.Workspaces | 5.0.0 | MIT | https://github.com/dotnet/roslyn |
| Microsoft.CodeAnalysis.CSharp | 5.0.0 | MIT | https://github.com/dotnet/roslyn |
| Microsoft.CodeAnalysis.Common | 5.0.0 | MIT | https://github.com/dotnet/roslyn |
| Microsoft.CodeAnalysis.Workspaces.Common | 5.0.0 | MIT | https://github.com/dotnet/roslyn |
| Microsoft.CodeAnalysis.Workspaces.MSBuild | 5.0.0 | MIT | https://github.com/dotnet/roslyn |
| Microsoft.Data.Sqlite.Core | 10.0.15 | MIT | https://docs.microsoft.com/dotnet/standard/data/sqlite/ |
| Microsoft.EntityFrameworkCore.Abstractions | 10.0.15 | MIT | https://docs.microsoft.com/ef/core/ |
| Microsoft.EntityFrameworkCore.Analyzers | 10.0.15 | MIT | https://docs.microsoft.com/ef/core/ |
| Microsoft.EntityFrameworkCore.Design | 10.0.15 | MIT | https://docs.microsoft.com/ef/core/ |
| Microsoft.EntityFrameworkCore.Relational | 10.0.15 | MIT | https://docs.microsoft.com/ef/core/ |
| Microsoft.EntityFrameworkCore.Sqlite.Core | 10.0.15 | MIT | https://docs.microsoft.com/ef/core/ |
| Microsoft.EntityFrameworkCore | 10.0.15 | MIT | https://docs.microsoft.com/ef/core/ |
| Microsoft.Extensions.DependencyModel | 10.0.15 | MIT | https://dot.net/ |
| Microsoft.VisualStudio.SolutionPersistence | 1.0.52 | MIT | https://github.com/microsoft/vs-solutionpersistence |
| Microsoft.Win32.SystemEvents | 10.0.15 | MIT | https://dot.net/ |
| Mono.TextTemplating | 3.0.0 | MIT | https://github.com/mono/t4 |
| Newtonsoft.Json | 13.0.4 | MIT | https://www.newtonsoft.com/json |
| PDFsharp | 6.2.3 | MIT | https://docs.pdfsharp.net/ |
| QRCoder | 1.9.0 | MIT | https://licenses.nuget.org/MIT |
| SQLitePCLRaw.bundle_e_sqlcipher | 2.1.11 | Apache-2.0 | https://licenses.nuget.org/Apache-2.0 |
| SQLitePCLRaw.core | 2.1.13 | Apache-2.0 | https://licenses.nuget.org/Apache-2.0 |
| SQLitePCLRaw.lib.e_sqlcipher | 2.1.11 | Apache-2.0 | https://licenses.nuget.org/Apache-2.0 |
| SQLitePCLRaw.provider.e_sqlcipher | 2.1.11 | Apache-2.0 | https://licenses.nuget.org/Apache-2.0 |
| System.CodeDom | 6.0.0 | MIT | https://dot.net/ |
| System.Composition.AttributedModel | 9.0.0 | MIT | https://dot.net/ |
| System.Composition.Convention | 9.0.0 | MIT | https://dot.net/ |
| System.Composition.Hosting | 9.0.0 | MIT | https://dot.net/ |
| System.Composition.Runtime | 9.0.0 | MIT | https://dot.net/ |
| System.Composition.TypedParts | 9.0.0 | MIT | https://dot.net/ |
| System.Composition | 9.0.0 | MIT | https://dot.net/ |
| System.Drawing.Common | 10.0.15 | MIT | https://github.com/dotnet/winforms |
| System.Security.Cryptography.Pkcs | 10.0.15 | MIT | https://dot.net/ |
| System.Security.Cryptography.ProtectedData | 10.0.15 | MIT | https://dot.net/ |

## ATK reference
The pinned schema/reference is MIT licensed. Copyright and full terms: docs/licenses/ATK-reference-LICENSE.txt. Commit: 97366ef31ab1c6b4ebd9326647250d0230ed2cef.

## SQLite / SQLCipher
SQLite is in the public domain. SQLCipher open-source code is distributed under its BSD-style terms; SQLitePCLRaw wrappers use Apache-2.0. Confirm any separately selected commercial codec/provider license before substitution. The bundled SQLCipher library is the pinned open-source package, not a commercial license claim.

## Product and official documents
No license to ATK marks or approval of ThesisPOS is granted by inclusion of public reference documents. Applicant-supplied branding and fiscal artwork require the appropriate authority. The owner must approve the final distribution license for their product; this notice does not change third-party rights.
