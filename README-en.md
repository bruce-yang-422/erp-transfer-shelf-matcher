<div align="center">

<img src="assets/logo.svg" alt="ERP Transfer Order Shelf Matcher logo" width="120" height="120">

# ERP Transfer Order Shelf Matcher

**ERP 調出單櫃位比對工具**

Import an ERP `ITR82A` transfer order PDF, look up shelf locations from a local inventory cache, and export the result to CSV or Excel — entirely offline.

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF%20%2B%20WPF--UI-0F766E)](https://github.com/lepoco/wpfui)
[![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)](#getting-started)
[![Arch](https://img.shields.io/badge/arch-x64%20%7C%20x86-555)](#getting-started)
[![Offline](https://img.shields.io/badge/network-offline%20only-2E7D32)](#offline-and-security-constraints)
[![License](https://img.shields.io/badge/license-proprietary-B91C1C)](#license)

[繁體中文](./README.md) | **English**

<img src="assets/banner-en.svg" alt="Three-step workflow: select the PDF, match shelf locations, export CSV or Excel" width="100%">

</div>

## Overview

Store staff receive transfer orders from the ERP as PDFs and then have to look up each item's shelf location by hand before picking. This C# WPF desktop app turns that into three steps: pick the PDF, review the match, download the file.

The app parses line items from the PDF by text coordinates, normalizes barcodes, matches them against a locally cached inventory sheet, and exports CSV or Excel files that keep the original line numbers and barcodes. Parsing, matching, caching, and exporting all happen on the local machine; the app makes no network requests.

## Features

- **Direct PDF import** — Open or drag in an ERP `ITR82A` transfer order that has a text layer. If no inventory cache exists yet, the selected PDF is held and processed automatically once an inventory CSV is imported.
- **Coordinate-based PDF parsing** — Uses `PdfPig` to read glyph positions, groups them into rows by baseline, splits columns using the header's X positions, and stops at the signature (「簽收」) line. It does not rely on plain-text extraction order.
- **Inventory CSV column mapping** — Locates the `barcode` and `loc` columns from a zero-based header row index. When column names differ or the file has no header, you can specify columns by letter (e.g. `F`, `C`, `AA`).
- **Clear inventory cache** — Use **Clear Cache** (「清除快取」) on the Inventory tab, then import the latest inventory CSV.
- **Lossless barcode matching**

  | Rule | Example |
  | --- | --- |
  | Keep leading zeros | `02321667` is handled as a string throughout |
  | Strip case-pack multipliers | `4710409495173*2` → `4710409495173` |
  | Strip trailing Chinese status labels | `4711506321723短效` → `4711506321723` |
  | Merge multiple locations | `C34-2 / 短效倉` |

- **CSV and Excel export** — CSV is UTF-8 with BOM, with every field double-quoted. Excel output is a single worksheet that mirrors the transfer order layout, with a yellow-headed shelf location column to the right of the amount and barcodes stored as text.
- **Output settings** — Choose the output folder and build file name templates with drag-and-drop field tokens and a live preview. Pick how name collisions are handled: append export timestamp, overwrite, zero-padded number, or parenthesized number.
- **History** — Lists today's results and lets you re-export any of them with the current output settings.
- **Keyboard shortcuts** — In the result panel, press `C` to download CSV or `E` to download Excel.
- **Single instance** — Launching the app again prompts you to switch to the window that is already open.

## How it works

```mermaid
flowchart LR
    PDF["ITR82A transfer order PDF"] --> Parse["PdfPig coordinate parsing"]
    Sheet["Google Sheet<br/>(downloaded manually in browser)"] --> CSV["Inventory CSV"]
    CSV --> Map["Column mapping<br/>barcode / loc"]
    Map --> Cache[("Local inventory cache<br/>inventory.json")]
    Parse --> Match["Barcode normalization<br/>and location lookup"]
    Cache --> Match
    Match --> Result["Result<br/>order no. · store · line count · unmatched"]
    Result --> OutCSV["Plain CSV"]
    Result --> OutXlsx["Matched Excel"]
    Result --> History[("History<br/>History/yyyy-MM-dd")]
```

## Getting started

### Portable packages

Download the portable v1.0.0 ZIP for your Windows architecture. [GitHub Releases v1.0.0](https://github.com/bruce-yang-422/erp-transfer-shelf-matcher/releases/tag/v1.0.0)

| Platform | Direct ZIP download |
| --- | --- |
| Windows 10/11, 64-bit Intel or AMD | [erp-transfer-shelf-matcher-v1.0.0-win-x64.zip](https://github.com/bruce-yang-422/erp-transfer-shelf-matcher/releases/download/v1.0.0/erp-transfer-shelf-matcher-v1.0.0-win-x64.zip) |
| Windows 10, 32-bit | [erp-transfer-shelf-matcher-v1.0.0-win-x86.zip](https://github.com/bruce-yang-422/erp-transfer-shelf-matcher/releases/download/v1.0.0/erp-transfer-shelf-matcher-v1.0.0-win-x86.zip) |

Extract the ZIP and run the `.exe` with the same name as the archive. Each package includes the .NET runtime and `THIRD-PARTY-NOTICES.txt`. To begin, open the **Transfer Order PDF** (「調出單 PDF」) tab and select or drop a PDF. If a file operation is in progress when you close the window, the app finishes that operation before exiting.

### Build from source

Install the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) and run the following from the repository root. The first build restores the NuGet packages.

```powershell
dotnet publish .\src\ErpTransferShelfMatcher\ErpPrintInterceptor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\artifacts\publish\win-x64
```

For the 32-bit build, set the RID to `win-x86` and the output folder to `.\artifacts\publish\win-x86`. To prepare a GitHub Releases asset, name the executable using the product name, version, and architecture, then zip it with `THIRD-PARTY-NOTICES.txt` in `releases/`.

## Usage

> The UI is in Traditional Chinese. Labels are shown below with their original text in brackets.

1. **Select a PDF** — On the **Transfer Order PDF** (「調出單 PDF」) tab, select or drop a local PDF. If the file lives on another computer or a network share, copy it locally first.
2. **Import inventory (first run, or when locations change)** — Sign in to a Google account with view access in your browser and download the shelf sheet (「櫃位總表」) as CSV. On the **Inventory** (「庫存總表」) tab, select the CSV, confirm the barcode and location columns in the preview, then click **Import Inventory CSV** (「匯入庫存 CSV」). For the current sheet, the header row index is `1`, mapping column F to `barcode` and column C to `loc`.
3. **Review and download** — Check the order number, store, line count, and the number of items without a location (「無櫃位」), then click **Download Plain CSV** (「下載純淨 CSV」) or **Download Matched Excel** (「下載比對 Excel」).

For a step-by-step guide with screenshots, manual column mapping, and output settings, see the [staff quick-start guide](./docs/同事操作懶人包.md) (Traditional Chinese).

### File name templates

| Preset | Template | Example Excel file name |
| --- | --- | --- |
| Standard (default) | `調出單_{單號}` | `調出單_20261214005.xlsx` |
| Store reconciliation | `{調入店別}_{調出日期}_{單號}` | `成泰店_20261214_20261214005.xlsx` |
| With export timestamp | `調出單_{單號}_{匯出日期}_{匯出時間}` | `調出單_20261214005_20261215_150422.xlsx` |

### Where files are stored

| Item | Location |
| --- | --- |
| Exports | The output folder shown at the bottom of the window. The default location is under Windows Downloads. |
| Output settings | `%LOCALAPPDATA%\ErpPrintInterceptor\settings.json` |
| Inventory cache | `%LOCALAPPDATA%\ErpPrintInterceptor\inventory.json` |
| History | `%LOCALAPPDATA%\ErpPrintInterceptor\History\yyyy-MM-dd\` |

## Helper script

[`tools/Find-ErpPrintSource.ps1`](./tools/Find-ErpPrintSource.ps1) helps you locate the ERP client on the machine and watch folders for newly created PDFs, so you can find out where the ERP saves its PDF exports.

```powershell
# Find shortcuts, running processes, and installed apps whose names contain "ERP"
.\tools\Find-ErpPrintSource.ps1

# Use custom keywords and watch for new or changed PDFs for 120 seconds
.\tools\Find-ErpPrintSource.ps1 -Keyword ERP, 調出 -WatchSeconds 120

# Watch a specific folder
.\tools\Find-ErpPrintSource.ps1 -WatchSeconds 60 -PdfFolder D:\ERP\Export
```

Without `-PdfFolder`, the script watches whichever of `C:\ERP_Watch`, Downloads, Desktop, and Documents exist as local folders.

## Offline and security constraints

The app is designed to run fully offline:

- No Google sign-in, OAuth, API keys, or cloud credentials of any kind.
- No calls to the Google Sheets or Drive APIs; the inventory sheet is always downloaded manually as CSV in a browser.
- No outbound network traffic — no auto-update, telemetry, or online license checks.
- PDFs, inventory data, and results stay on the local disk.

See [Section 7 of the design spec](./docs/ERP%20調出單%20PDF%20匯入與本機櫃位比對工具設計企劃書.md#7-禁止事項與安全限制) (Traditional Chinese) for the full list of prohibitions and acceptance checks.

## Tech stack

| Purpose | Package |
| --- | --- |
| Framework | C# / WPF (.NET 8, `net8.0-windows`) |
| UI library | [WPF-UI](https://github.com/lepoco/wpfui) 4.3.0 (Fluent Design) |
| PDF parsing | [PdfPig](https://github.com/UglyToad/PdfPig) 0.1.16 |
| Excel generation | [ClosedXML](https://github.com/ClosedXML/ClosedXML) 0.105.1 |

## Project structure

```text
erp-transfer-shelf-matcher/
├── assets/
│   ├── banner.svg / banner-en.svg   # README banners (zh / en)
│   ├── logo.ico
│   └── logo.svg
├── docs/
│   ├── ERP 調出單 PDF 匯入與本機櫃位比對工具設計企劃書.md   # Design spec
│   ├── 同事操作懶人包.md                                   # Staff quick-start guide
│   └── screenshots/                 # Screenshots for the guide
├── src/ErpTransferShelfMatcher/
│   ├── App.xaml(.cs)                # Entry point, single instance, accent color
│   ├── MainWindow.xaml(.cs)         # Main window: PDF, inventory, output settings, history
│   ├── TransferResultView.xaml(.cs) # Match result and download buttons
│   ├── FileNameTokenEditor.xaml(.cs)# File name template token editor
│   ├── TransferPdf.cs               # ITR82A coordinate-based PDF parser
│   ├── InventoryCsv.cs              # Inventory CSV reader and column mapping
│   ├── Models.cs                    # Data models and barcode normalization
│   ├── TransferExport.cs            # CSV / Excel export
│   ├── ExportFileNaming.cs          # File name templates and collision handling
│   ├── LocalStore.cs                # Settings, cache, and history storage
│   └── ErpPrintInterceptor.csproj
├── tools/
│   └── Find-ErpPrintSource.ps1      # Locate the ERP client and its PDF output folder
├── releases/                        # ZIP assets for GitHub Releases (ignored by Git)
└── THIRD-PARTY-NOTICES.txt
```

## Documentation

- [Staff quick-start guide](./docs/同事操作懶人包.md) — Illustrated walkthrough for front-line staff (Traditional Chinese).
- [Design spec](./docs/ERP%20調出單%20PDF%20匯入與本機櫃位比對工具設計企劃書.md) — Functional spec, UX flows, output formats, and security constraints (Traditional Chinese).

## License

This is a private, internal project and is not licensed for external use. Do not copy, distribute, or publish its source code or binaries without permission.

Third-party components bundled in the release are used under their own licenses; see [THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt) for the full license and attribution texts.
