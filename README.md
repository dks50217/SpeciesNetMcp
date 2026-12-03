# SpeciesNetMcp

把 [Google SpeciesNet](https://github.com/google/cameratrapai) 包成 MCP server（.NET 10），讓 Claude 等 AI 工具能直接辨識野生動物照片、掃描自動相機資料夾。

```
AI 工具 / 範例 Client ──stdio => SpeciesNetMcp ──HTTP─ => SpeciesNet（Docker）
```

## 工具

| 工具 | 用途 |
|---|---|
| `identify_photo` | 辨識單張照片，回傳物種、每個框的位置與物種，以及畫好框的圖片 |
| `scan_folder` | 辨識整個資料夾（含子資料夾），結果存成資料夾裡的 `speciesnet-results.csv`，中斷後可續跑 |
| `find_photos` | 從掃描結果找出某物種的照片 |

## 快速啟動

1. 啟動 SpeciesNet，`PHOTOS_DIR` 是你的照片資料夾（唯讀掛載）：

   ```powershell
   $env:PHOTOS_DIR = "D:\CameraTraps"     # Linux / macOS：export PHOTOS_DIR=~/CameraTraps
   docker compose up -d --build
   ```

   第一次啟動要下載模型（約 250 MB），用 `docker compose logs -f` 看進度。

2. 加到 MCP client，以 Claude Code 為例：

   ```bash
   claude mcp add speciesnet -e SpeciesNet__HostRoot=D:\CameraTraps -- dotnet run --project <repo>/src/SpeciesNetMcp
   ```

   其他 MCP client 的設定方式相同：指令是 `dotnet run --project <repo>/src/SpeciesNetMcp`，環境變數 `SpeciesNet__HostRoot` 設成跟 `PHOTOS_DIR` 相同的資料夾。

之後就能直接問：「掃描 D:\CameraTraps\CAM03，台灣拍的，有哪些動物？」

## 範例 Client

兩個都是對話式介面：你用自然語言提問，LLM（任何 OpenAI 相容 API）自己決定呼叫哪個工具。兩者都會自動啟動 MCP server，所以只要先完成上面的第 1 步。

```bash
cd samples/SpeciesNetMcp.Desktop
dotnet user-secrets set Chat:ApiKey <your key>    # 或設定 OPENAI_API_KEY，兩個範例共用
```

| 範例 | 執行 |
|---|---|
| 桌面版（Avalonia，Windows / Linux / macOS） | `dotnet run --project samples/SpeciesNetMcp.Desktop` |
| 網頁版（Blazor Server） | `dotnet run --project samples/SpeciesNetMcp.Chat --launch-profile http`，開 http://localhost:5241 |

模型與端點在各自的 `appsettings.json` 設定（`Chat:Model`、`Chat:Endpoint`，例如 Ollama 用 `http://localhost:11434/v1`），`SpeciesNet:HostRoot` 也可以寫在這裡。

## 設定

| 環境變數 | 預設 | 說明 |
|---|---|---|
| `SpeciesNet__HostRoot` | （空） | 掛進容器的照片資料夾。空白代表 SpeciesNet 直接跑在本機，可以讀任何路徑 |
| `SpeciesNet__ContainerRoot` | `/photos` | 容器內的掛載點 |
| `SpeciesNet__BaseUrl` | `http://localhost:8000` | SpeciesNet server 位址 |

## 已知限制

- 只用 CPU，一張照片約 5–10 秒。
- 只能辨識 `PHOTOS_DIR` 底下的照片；範例 Client 會把資料夾外的照片複製到 `PHOTOS_DIR/chat-uploads`，不會自動清除。
- `scan_folder` 會在照片資料夾寫入 CSV，資料夾必須可寫入；同一個資料夾不要同時掃描兩次。
- Linux 上畫框需要 fontconfig 和字型（`apt install libfontconfig1 fonts-dejavu-core`），沒有的話仍會回傳文字結果。
