# ERP 列印輸出攔截與櫃位比對工具 (`erp-print-interceptor`)

<img src="assets/logo.svg" alt="ERP 單據攔截小幫手標誌" width="96" height="96">

> **應用程式顯示名稱：** ERP 單據攔截小幫手  
> **架構定位：** 本機離線 C# WPF 桌面常駐工具（熱資料夾攔截架構，零網路與雲端 API 依賴）

## 開啟工具

Windows 10／11 的 Intel 或 AMD 64 位元電腦請執行 `dist\ErpPrintInterceptor.exe`。Windows 10 的 32 位元電腦請使用 `dist\win-x86\ErpPrintInterceptor.exe`。兩個版本均為免安裝執行檔，內含 .NET 執行階段。初次執行會顯示庫存匯入畫面。之後可從 Windows 系統匣開啟主視窗、暫停或恢復監看。

從原始碼發行時，在專案根目錄執行下列指令。首次建置需還原 NuGet 套件。

```powershell
dotnet publish .\src\ErpPrintInterceptor\ErpPrintInterceptor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\dist
```

建置 32 位元版時，將 RID 改成 `win-x86`，輸出資料夾改成 `.\dist\win-x86`。日常操作可參考 [同事操作懶人包](./同事操作懶人包.md)，套件授權見 [第三方授權聲明](./THIRD-PARTY-NOTICES.txt)。

## 專案簡介
**ERP 單據攔截小幫手** 專為取代傳統「ERP 存出 PDF → 外部網頁轉檔 → 手動比對貼上櫃位」的人工作業而設計。工具於 Windows 系統匣常駐運作，能在背景即時攔截匯出的調出單 PDF，依文字座標解析明細、自動清洗條碼並與本機庫存櫃位快取進行比對，最後提供一鍵下載**全引號零失真 CSV (`"X","X","X"`)** 或**單分頁比對 Excel (`.xlsx`)**。

---

## 核心功能與特色
* **熱資料夾毫秒級攔截：** 監看本機資料夾（預設 `C:\ERP_Watch\`，可在「監看設定」更改），偵測到新匯出的調出單 PDF 即刻解析，無需安裝任何虛擬印表機驅動。
* **彈性庫存總表匯入：** 支援手動匯入自 Google Sheets 下載的 `.csv` 檔，提供可調式標題列索引（`0, 1, 2...`，預設 `1`）自動鎖定 `barcode` 與 `loc` 欄位並寫入本機快取。
* **條碼雙向防失真清洗：**
  * 強制以字串處理條碼，完整保留開頭為 `0` 的編碼（如 `02321667`）。
  * 雙向剝離箱規乘數尾碼（如 `*2`、`*24`）及中文狀態標記（如 `短效`），還原原始單品條碼進行精準配對。
  * 自動合併同條碼多儲位（如 `C34-2 / 短效倉`），維持原單明細列數不膨脹。
* **雙按鈕一鍵匯出：**
  * **下載純淨 CSV：** 強制全欄位雙引號包覆（`"X","X","X"`）、`UTF-8 with BOM` 編碼，隔絕品名與千分位逗號跑位。
  * **下載比對 Excel：** 保留原單據表頭與格線排版，僅於金額右側新增「櫃位」欄（單一工作表，無多餘參考分頁）。
* **完全離線安全合規：** 零帳號登入、零 API 金鑰、零對外網路連線，確保公司單據與庫存機密不外流。

---

## 技術堆疊
* **開發框架：** C# / WPF (.NET 8)
* **UI 元件庫：** `WPF-UI` (Fluent Design 風格)
* **PDF 解析引擎：** `PdfPig`
* **Excel 產出引擎：** `ClosedXML`

---

## 確認 PDF 存放位置與監看設定

工具監看的是 ERP 調出單 PDF 存到的本機資料夾。設定時只需要該資料夾路徑。

1. 在公司 ERP 開啟一張調出單，從「列印預覽」試匯出一份 PDF。
2. 如果畫面出現「另存新檔」，可直接選擇預設監看資料夾 `C:\ERP_Watch\`。如果 PDF 由瀏覽器自動下載，從瀏覽器的下載清單對該檔案選擇「在資料夾中顯示」，確認實際存放位置。
3. 如果公司已有固定的本機 PDF 存放位置，在工具的「監看設定」選擇該資料夾。之後匯出的 PDF 要存進目前設定的監看資料夾。

### 用診斷腳本搜尋 ERP 與追蹤 PDF

在平常操作 ERP 的 Windows 電腦上，先開啟 ERP，再從本專案資料夾執行 PowerShell 指令。

```powershell
.\tools\Find-ErpPrintSource.ps1 -WatchSeconds 90
```

腳本會用 `ERP` 搜尋桌面與開始功能表捷徑、執行中的程式和已安裝應用程式，再觀察現有的 `C:\ERP_Watch`、下載、桌面與文件資料夾。畫面顯示 `Export or print a transfer order to PDF now.` 時，從 ERP 匯出一張調出單。若只有「列印」功能，可選擇 `Microsoft Print to PDF`，並在儲存視窗選擇資料夾。腳本顯示的 `Folder to watch:` 就是要填入「監看設定」的路徑。

若 ERP 的畫面或捷徑名稱有其他關鍵字，使用 `-Keyword '進銷存'`。PDF 存在其他位置時，使用 `-PdfFolder 'D:\ERP輸出'` 指定實際資料夾。追蹤範圍為所列資料夾的第一層。只想搜尋 ERP 時，省略 `-WatchSeconds`。

## 標準作業流程（SOP）
1. **更新庫存主檔（僅於倉管異動櫃位時執行）：** 自瀏覽器下載最新庫存總表 `.csv` → 拖曳匯入小工具 → 確認標題列索引並存入本機快取。
2. **攔截調出單（日常作業）：** 於 ERP 預覽列印畫面匯出 PDF 至目前設定的監看資料夾 → 右下角彈出「攔截完成」視窗 → 點擊 **`[下載純淨 CSV]`** 或 **`[下載比對 Excel]`**。

主視窗的「監看設定」可更改熱資料夾和輸出資料夾。程式開始監看後，會處理新存入或覆寫的 PDF。快取、設定、今日處理紀錄及預設輸出資料夾位於 `%LOCALAPPDATA%\ErpPrintInterceptor`。要重新處理啟動前已存在的 PDF，可從 ERP 重新匯出，或把該 PDF 複製進熱資料夾。
