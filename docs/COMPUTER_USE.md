# Local computer use

The browser Desktop Agent prepares a sales order in the signed-in DemoERP session. Open Agent Control Center, select a synthetic purchase order PDF and enter or dictate a request to prepare it. Review the customer, product quantities, PDF and ERP prices, and total. Select the review checkbox and use **Approve and save in ERP**. The normal order screen displays the resulting pending order number.

```mermaid
flowchart LR
    U[Signed-in user] --> P[PDF intake]
    P --> X[PdfPig or local OCR]
    X --> M[Ollama field extraction]
    M --> R[Existing ERP draft reader]
    R --> D[Browser order provider]
    D --> H[Explicit review]
    H --> F[Existing order form]
    F --> O[Order service and audit]
```

## Setup

The flags default to false. Configure the Windows API process before starting it. Keep the Ollama endpoint on its existing numeric loopback address.

```powershell
$env:LocalInteraction__ComputerUseEnabled = 'true'
$env:LocalInteraction__PdfToPpmExecutable = (Get-Command pdftoppm.exe).Source
$env:LocalInteraction__TesseractExecutable = 'C:\Tools\Tesseract-OCR\tesseract.exe'
$env:TESSDATA_PREFIX = 'C:\Tools\Tesseract-OCR\tessdata'
```

Install Tesseract with the Turkish and English data before testing scanned documents. Text PDFs work without Poppler or Tesseract. The API accepts files up to 5 MiB and up to five pages. Exact active catalog names are supported in this version. The ERP product master currently has no SKU field for resolving code-only documents. Ambiguous and unmatched records stop preparation.

The browser provider verifies the order route, allowed controls, line amounts and total. A user-bound, expiring review ticket ties the existing order save to the reviewed customer, warehouse, quantities and prices. The order transaction uses advisory locks and an audit marker to prevent repeat submissions for the same PDF or customer reference. Uncertain saves stop for manual inspection of the normal order list. Browser automation uses the normal form, and that form makes its existing API request.

## Native Windows diagnostic

```powershell
dotnet run --project tools/DemoErp.WindowsComputerUse -- --self-test
```

Run this in an interactive Windows session. The worker launches and allowlists its own synthetic WPF window, finds controls by Automation ID, exercises Windows UI Automation value and invoke patterns, captures the window to memory and verifies the visible result. The command emits timing, CPU and memory measurements. The worker has no network listener. It does not handle arbitrary applications, OCR of arbitrary screens, or native ERP order entry. A backend bridge and a general Windows allowlist would be separate work.

DOM and Windows accessibility selectors cover the current test surfaces. FlaUI is an alternative .NET UIA wrapper. OpenCV and a vision model would be fallbacks for inaccessible interfaces. Neither is required for the tested browser workflow. The configured Qwen3 models process text. The scope and measurements are recorded in [local AI test results](LOCAL_AI_TEST_RESULTS.md).

[Tesseract Windows distribution guidance](https://tesseract-ocr.github.io/tessdoc/Installation.html) · [Playwright locators](https://playwright.dev/docs/locators) · [FlaUI](https://github.com/FlaUI/FlaUI)
