# ERP 列印輸出攔截與櫃位比對工具 (`erp-print-interceptor`)

<img src="assets/logo.svg" alt="ERP 單據攔截小幫手標誌" width="96" height="96">

> **應用程式顯示名稱**　ERP 單據攔截小幫手
>
> **架構定位**　以調出單 PDF 為輸入的本機離線 C# WPF 桌面工具

## 開啟工具

Windows 10／11 的 Intel 或 AMD 64 位元電腦請執行 `dist\ErpPrintInterceptor.exe`。Windows 10 的 32 位元電腦請使用 `dist\win-x86\ErpPrintInterceptor.exe`。兩個版本均為免安裝執行檔，內含 .NET 執行階段。開啟後可在「調出單 PDF」分頁選取或拖曳 PDF。

按主視窗右上角的 X 會結束程式。若檔案作業正在進行，完成後會自動關閉。

從原始碼發行時，在專案根目錄執行下列指令。首次建置需還原 NuGet 套件。

```powershell
dotnet publish .\src\ErpPrintInterceptor\ErpPrintInterceptor.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true -p:DebugType=None -p:DebugSymbols=false -o .\dist
```

建置 32 位元版時，將 RID 改成 `win-x86`，輸出資料夾改成 `.\dist\win-x86`。日常操作可參考 [同事操作懶人包](./同事操作懶人包.md)，套件授權見 [第三方授權聲明](./THIRD-PARTY-NOTICES.txt)。

## 專案簡介
選取本機的 ERP 調出單 PDF 後，工具依文字座標解析明細、自動清洗條碼，並與本機庫存快取比對。完成後可在同一頁查看比對結果並匯出 CSV 或 Excel。

---

## 核心功能與特色
* **直接匯入 PDF**　選取或拖曳具文字層的 ERP `ITR82A` 調出單。庫存 CSV 匯入後會接續處理原先選定的 PDF。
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

## 標準作業流程（SOP）

1. 在「調出單 PDF」選取或拖曳本機 PDF。若 PDF 位於另一台電腦，先複製到本機。
2. 有庫存快取就直接比對。若畫面提示缺少快取，匯入庫存總表 CSV 並確認 `barcode`、`loc` 欄位，工具接著處理原先選取的 PDF。
3. 在同一頁核對單號、店別、總項次和「無櫃位」筆數，再選擇「下載純淨 CSV」或「下載比對 Excel」。

CSV 和 Excel 預設儲存在 Windows「下載」中的 `ErpPrintInterceptor` 資料夾，可在「輸出設定」更改。快取、設定及處理紀錄位於 `%LOCALAPPDATA%\ErpPrintInterceptor`。

在「輸出設定」可直接編輯固定文字、拖曳排列或刪除變數標籤。可按 `/` 或 `{` 選欄位、快選分隔符號，並另存自己的範本。選取單據後，畫面會以該單據預覽 CSV、Excel 與店別空白的檔名。

同名時預設加上匯出時間，例如 `調出單_20261214005_20261215_150422.xlsx`。也可選擇覆蓋、補零流水號 `_001`、`_002` 或括號編號 ` (2)`、` (3)`。之前已啟用括號編號的設定會沿用該選項。
