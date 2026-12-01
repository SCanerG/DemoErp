# Local computer use

The browser Desktop Agent prepares a sales order in the signed-in DemoERP session. In Agent Control Center, select a synthetic purchase order PDF, then type or dictate a request that names the document and the order. Review the customer, product quantities, PDF and ERP prices and total. Tick the review box and use **Approve and save in ERP**. The normal order screen shows the new pending order number.

```mermaid
flowchart LR
    U[Typed or transcribed prompt] --> S[Server intent check]
    P[PDF] --> X[PdfPig or local OCR]
    S --> X --> M[Ollama field extraction] --> R[ERP draft reader]
    R --> H[Desktop harness fills the order form]
    H --> A[Human review and trusted click]
    A --> F[Existing order form] --> O[Order service, duplicate guard, audit]
    S -.-> C[Agent Control Center run history and cancel]
```

## What is deterministic

Only field extraction calls the model, once per document. Intent check, validation, customer and product resolution, prices, totals, screen verification, approval, save and result verification are application code. The model returns no UI actions and runs no operating system command.

## Desktop Agent tools

`frontend/src/localInteraction/desktopAgent.ts` defines `ComputerUseProvider` (screen capture, screen understanding, action execution) and `DesktopHarness` with these tools:

`capture_screen`, `inspect_ui`, `find_element`, `click_element`, `type_text`, `press_key`, `scroll`, `read_text`, `wait_for_element`, `switch_window`, `verify_screen`, `request_user_approval`, `stop_execution`.

Rules enforced by the harness:

- Only the declared order screen routes and `data-local-control` markers are reachable.
- Writes are limited to customer, product and quantity, and each write is read back.
- Clicks are limited to **Add item** and **Create order**. The latter needs one approval granted by a trusted browser gesture, and the approval is used once.
- `press_key` allows Tab and Escape, so Enter cannot bypass approval.
- 300 tool steps and 60 seconds per phase. A save is never retried.
- Escape or **Stop Desktop Agent** stops the harness, the request, the microphone and playback.

The browser `capture_screen` is a structured snapshot of the declared controls, not an image. Element resolution order today is: DOM markers, then a taught workflow for step order, then stop and ask the user. OCR of screens and a vision model are not implemented. The configured Qwen3 model reads text only.

## Setup

Flags default to off. Set them before starting the native Windows API.

```powershell
$env:LocalInteraction__ComputerUseEnabled = 'true'
```

```powershell
$env:LocalInteraction__TesseractExecutable = 'C:\Tools\Tesseract-OCR\tesseract.exe'
$env:TESSDATA_PREFIX = 'C:\Tools\Tesseract-OCR\tessdata'
```

Install Tesseract with Turkish and English data for scanned documents. Poppler is optional (`LocalInteraction__PdfToPpmExecutable`). Without it, a scanned page must consist of exactly one embedded image and no text; other layouts are refused. The API accepts up to 5 MiB and five pages.

The disposable acceptance run starts its own PostgreSQL on port 55601, the API on 5082 and the frontend on 3028. `ToolRoot` holds the extracted Whisper, eSpeak NG and Tesseract folders, `ggml-base.bin` and a synthetic microphone WAV.

```powershell
.\scripts\test-local-interaction.ps1 -ToolRoot ..\work\local-interaction-tools
```

## Safety behaviour

Ambiguous or unmatched customers and products stop preparation. A differing document price is reported and the ERP price is kept. A price change after review, a ticket of another user and a repeated document or customer reference are refused by the server. If the save result cannot be verified, the agent asks you to check the order list and does not retry. PDF content is treated as untrusted data.

The server records each preparation as a `desktop` run with document, extraction and order steps, so it appears in Agent Control Center and can be cancelled. Individual browser clicks are not stored in the audit log; the order creation is.

## Native Windows diagnostic

```powershell
dotnet run --project tools/DemoErp.WindowsComputerUse -- --self-test
```

The worker starts its own synthetic WPF window and uses UI Automation value and invoke patterns plus window capture. It is a separate diagnostic: it does not implement the TypeScript provider contract, has no connection to the backend and does not enter ERP orders. A native provider with an authenticated channel to the backend and a window allowlist is future work.

Results are in [local AI test results](LOCAL_AI_TEST_RESULTS.md).
