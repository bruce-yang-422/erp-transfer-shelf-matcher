<div align="center">

<img src="assets/logo.svg" alt="ERP 調出單櫃位比對工具標誌" width="120" height="120">

# ERP 調出單櫃位比對工具

**ERP Transfer Order Shelf Matcher**

匯入 ERP `ITR82A` 調出單 PDF，比對本機庫存快取後補上櫃位，一鍵匯出 CSV 或 Excel。全程離線運作。

[![.NET 8](https://img.shields.io/badge/.NET-8.0-512BD4?logo=dotnet&logoColor=white)](https://dotnet.microsoft.com/)
[![WPF](https://img.shields.io/badge/UI-WPF%20%2B%20WPF--UI-0F766E)](https://github.com/lepoco/wpfui)
[![Windows 10/11](https://img.shields.io/badge/Windows-10%20%7C%2011-0078D4?logo=windows&logoColor=white)](#建置與執行)
[![Arch](https://img.shields.io/badge/arch-x64%20%7C%20x86-555)](#建置與執行)
[![Offline](https://img.shields.io/badge/network-offline%20only-2E7D32)](#離線與安全限制)
[![License](https://img.shields.io/badge/license-proprietary-B91C1C)](#授權)

**繁體中文** | [English](./README-en.md)

<img src="assets/banner.svg" alt="三步驟流程：選取調出單 PDF、條碼比對櫃位、匯出 CSV 或 Excel" width="100%">

</div>

## 專案簡介

門市同事拿到 ERP 調出單 PDF 後，通常得逐筆查櫃位才能揀貨。這套 C# WPF 桌面工具把流程縮成三步：選取 PDF、確認比對結果、下載檔案。

工具依文字座標解析 PDF 明細，清洗條碼後與本機庫存快取比對，再輸出維持原單項次與條碼的 CSV 或 Excel。讀取、比對、快取與匯出全部在本機完成，不發出任何網路請求。

## 核心功能

- **直接匯入 PDF**：選取或拖曳具文字層的 ERP `ITR82A` 調出單。尚無庫存快取時會保留已選的 PDF，等庫存 CSV 匯入後自動接續比對。
- **座標式 PDF 解析**：以 `PdfPig` 讀取字元座標，依基線分列、依表頭 X 座標切欄，遇「簽收」即停止，不依賴純文字抽取順序。
- **庫存 CSV 欄位對應**：依從 `0` 起算的標題列索引自動找出 `barcode` 與 `loc` 欄。欄名不同或沒有標題列時，可手動指定欄位字母（例如 `F`、`C`、`AA`）。
- **清除庫存快取**　可在「庫存總表」的「本機庫存快取」卡片清除快取，再重新匯入最新庫存 CSV。
- **防失真條碼比對**：

  | 規則 | 範例 |
  | --- | --- |
  | 保留前置零 | `02321667` 全程以字串處理 |
  | 剝除箱規乘數 | `4710409495173*2` → `4710409495173` |
  | 剝除中文狀態尾碼 | `4711506321723短效` → `4711506321723` |
  | 合併多個儲位 | `C34-2 / 短效倉` |

- **CSV 與 Excel 輸出**：CSV 採 UTF-8 with BOM，所有欄位以雙引號包覆。Excel 為單一工作表，依調出單版式配置固定表頭，金額右側加上黃底「櫃位」欄，條碼欄使用文字格式。
- **輸出設定**：可自訂輸出資料夾與檔名範本（拖曳欄位標籤、即時預覽），並選擇同名檔案的處理方式：加上匯出時間、覆蓋、補零編號或括號編號。
- **處理紀錄**：列出當日比對結果，可用目前的輸出設定重新匯出。
- **鍵盤快速鍵**：在比對結果區按 `C` 下載 CSV、按 `E` 下載 Excel。
- **單一執行個體**：重複開啟時會提示切回已開啟的主視窗。

## 運作流程

```mermaid
flowchart LR
    PDF["ITR82A 調出單 PDF"] --> Parse["PdfPig 座標解析"]
    Sheet["Google 試算表<br/>（瀏覽器手動下載）"] --> CSV["庫存 CSV"]
    CSV --> Map["欄位對應<br/>barcode / loc"]
    Map --> Cache[("本機庫存快取<br/>inventory.json")]
    Parse --> Match["條碼清洗與櫃位比對"]
    Cache --> Match
    Match --> Result["比對結果<br/>單號・店別・總項次・無櫃位"]
    Result --> OutCSV["純淨 CSV"]
    Result --> OutXlsx["比對 Excel"]
    Result --> History[("處理紀錄<br/>History/yyyy-MM-dd")]
```

## 建置與執行

### 免安裝版

依電腦架構下載 v1.0.0 免安裝版。[GitHub Releases v1.0.0](https://github.com/bruce-yang-422/erp-transfer-shelf-matcher/releases/tag/v1.0.0)

| 環境 | 直接下載 ZIP |
| --- | --- |
| Windows 10／11，Intel 或 AMD 64 位元 | [erp-transfer-shelf-matcher-v1.0.0-win-x64.zip](https://github.com/bruce-yang-422/erp-transfer-shelf-matcher/releases/download/v1.0.0/erp-transfer-shelf-matcher-v1.0.0-win-x64.zip) |
| Windows 10，32 位元 | [erp-transfer-shelf-matcher-v1.0.0-win-x86.zip](https://github.com/bruce-yang-422/erp-transfer-shelf-matcher/releases/download/v1.0.0/erp-transfer-shelf-matcher-v1.0.0-win-x86.zip) |

解壓後，執行與 ZIP 同名的 `.exe`。包內已包含 .NET 執行階段與第三方授權聲明 `THIRD-PARTY-NOTICES.txt`。開啟後，在「調出單 PDF」分頁選取或拖曳 PDF 即可開始。按視窗右上角的 X 結束程式，若有檔案作業進行中，會等作業完成再關閉。

### 從原始碼建置

建置前請安裝 [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0)。在專案根目錄執行下列指令，首次建置會自動還原 NuGet 套件。

```powershell
dotnet publish .\src\ErpTransferShelfMatcher\ErpPrintInterceptor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\artifacts\publish\win-x64
```

建置 32 位元版時，將 RID 改為 `win-x86`，將輸出路徑改為 `.\artifacts\publish\win-x86`。製作 GitHub Releases 附件時，將執行檔依產品名稱、版本與架構命名，連同 `THIRD-PARTY-NOTICES.txt` 打包成 ZIP 放到 `releases/`。

## 使用方式

1. **選取 PDF**：在「調出單 PDF」分頁選取或拖曳本機 PDF。若檔案在其他電腦或共用磁碟，請先複製到本機。
2. **匯入庫存（首次使用或櫃位異動時）**：以有閱讀權限的 Google 帳號在瀏覽器下載「櫃位總表」工作表的 CSV，到「庫存總表」分頁選取 CSV，確認預覽中的條碼欄與櫃位欄後按「匯入庫存 CSV」。現行櫃位總表的標題列索引為 `1`，對應 F 欄 `barcode` 與 C 欄 `loc`。
3. **核對並下載**：核對單號、店別、總項次與「無櫃位」筆數，再按「下載純淨 CSV」或「下載比對 Excel」。

圖解步驟、手動指定欄位與輸出設定說明請見[同事操作懶人包](./docs/同事操作懶人包.md)。

### 檔名範本

| 常用範本 | 範本內容 | Excel 檔名範例 |
| --- | --- | --- |
| 標準單據（預設） | `調出單_{單號}` | `調出單_20261214005.xlsx` |
| 門市對帳用 | `{調入店別}_{調出日期}_{單號}` | `成泰店_20261214_20261214005.xlsx` |
| 含匯出時間戳 | `調出單_{單號}_{匯出日期}_{匯出時間}` | `調出單_20261214005_20261215_150422.xlsx` |

### 檔案存放位置

| 項目 | 路徑 |
| --- | --- |
| 匯出檔 | 視窗底部顯示的「輸出資料夾」，預設位於 Windows「下載」下 |
| 輸出設定 | `%LOCALAPPDATA%\ErpPrintInterceptor\settings.json` |
| 庫存快取 | `%LOCALAPPDATA%\ErpPrintInterceptor\inventory.json` |
| 處理紀錄 | `%LOCALAPPDATA%\ErpPrintInterceptor\History\yyyy-MM-dd\` |

## 輔助腳本

[`tools/Find-ErpPrintSource.ps1`](./tools/Find-ErpPrintSource.ps1) 可協助找出本機的 ERP 程式，並監看資料夾中新產生的 PDF，方便確認 ERP 匯出 PDF 的儲存位置。

```powershell
# 從捷徑、執行中程序與已安裝程式中找出名稱含「ERP」的項目
.\tools\Find-ErpPrintSource.ps1

# 指定關鍵字，並監看 120 秒內新增或變更的 PDF
.\tools\Find-ErpPrintSource.ps1 -Keyword ERP, 調出 -WatchSeconds 120

# 指定要監看的資料夾
.\tools\Find-ErpPrintSource.ps1 -WatchSeconds 60 -PdfFolder D:\ERP\Export
```

未指定 `-PdfFolder` 時，預設監看 `C:\ERP_Watch`、「下載」、桌面與「文件」中存在的本機資料夾。

## 離線與安全限制

本工具定位為完全離線的本機工具：

- 不使用 Google 登入、OAuth、API Key 或任何雲端憑證。
- 不呼叫 Google Sheets／Drive API，庫存總表一律由使用者在瀏覽器手動下載 CSV。
- 不連外網，沒有自動更新、使用紀錄回傳或線上授權檢查。
- PDF、庫存資料與比對結果只存放在本機硬碟。

完整的禁止事項與驗收方式請見[設計企劃書第 7 章](./docs/ERP%20調出單%20PDF%20匯入與本機櫃位比對工具設計企劃書.md#7-禁止事項與安全限制)。

## 技術堆疊

| 用途 | 套件 |
| --- | --- |
| 開發框架 | C# / WPF（.NET 8，`net8.0-windows`） |
| UI 元件庫 | [WPF-UI](https://github.com/lepoco/wpfui) 4.3.0（Fluent Design 風格） |
| PDF 解析 | [PdfPig](https://github.com/UglyToad/PdfPig) 0.1.16 |
| Excel 產出 | [ClosedXML](https://github.com/ClosedXML/ClosedXML) 0.105.1 |

## 專案結構

```text
erp-transfer-shelf-matcher/
├── assets/
│   ├── banner.svg / banner-en.svg   # README Banner（中／英）
│   ├── logo.ico
│   └── logo.svg
├── docs/
│   ├── ERP 調出單 PDF 匯入與本機櫃位比對工具設計企劃書.md
│   ├── 同事操作懶人包.md
│   └── screenshots/                 # 操作懶人包圖解
├── src/ErpTransferShelfMatcher/
│   ├── App.xaml(.cs)                # 進入點、單一執行個體、主題色
│   ├── MainWindow.xaml(.cs)         # 主視窗：PDF、庫存總表、輸出設定、處理紀錄
│   ├── TransferResultView.xaml(.cs) # 比對結果與下載按鈕
│   ├── FileNameTokenEditor.xaml(.cs)# 檔名範本標籤編輯器
│   ├── TransferPdf.cs               # ITR82A PDF 座標解析
│   ├── InventoryCsv.cs              # 庫存 CSV 讀取與欄位對應
│   ├── Models.cs                    # 資料模型與條碼正規化
│   ├── TransferExport.cs            # CSV／Excel 匯出
│   ├── ExportFileNaming.cs          # 檔名範本與同名處理
│   ├── LocalStore.cs                # 設定、快取與處理紀錄存取
│   └── ErpPrintInterceptor.csproj
├── tools/
│   └── Find-ErpPrintSource.ps1      # 尋找 ERP 程式與 PDF 輸出位置
├── releases/                        # 待上傳到 GitHub Releases 的 ZIP（由 Git 忽略）
└── THIRD-PARTY-NOTICES.txt
```

## 專案文件

- [同事操作懶人包](./docs/同事操作懶人包.md)：給第一線同事的圖解操作說明。
- [設計企劃書](./docs/ERP%20調出單%20PDF%20匯入與本機櫃位比對工具設計企劃書.md)：功能規格、UX 流程、輸出格式與安全限制。

## 授權

本專案為內部使用的私有專案，未對外開放授權。未經授權，請勿重製、散布或公開本專案的原始碼與執行檔。

發行版內含的第三方元件依各自授權條款使用，授權全文與聲明請見 [THIRD-PARTY-NOTICES.txt](./THIRD-PARTY-NOTICES.txt)。
