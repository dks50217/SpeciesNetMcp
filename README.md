# SpeciesNetMcp

把 [Google SpeciesNet](https://github.com/google/cameratrapai) 包成 MCP server（.NET 10），讓 AI 工具辨識野生動物照片、掃描自動相機資料夾。

```
AI 工具 / 範例 Client ──stdio => SpeciesNetMcp ──HTTP─ => SpeciesNet（Docker）
```

![桌面版範例：上傳照片，LLM 呼叫 identify_photo 並回傳框圖](docs/images/desktop-chat.png)

## 工具

| 工具 | 用途 |
|---|---|
| `identify_photo` | 辨識單張照片，回傳物種、每個框的位置和物種，以及畫好框的圖 |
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

   Claude Desktop：先 `dotnet publish src/SpeciesNetMcp -c Release -o C:\Tools\SpeciesNetMcp`，再到 Settings → Developer → Edit Config，在 `mcpServers` 加入：

   ```json
   "speciesnet": {
     "command": "C:\\Tools\\SpeciesNetMcp\\SpeciesNetMcp.exe",
     "env": { "SpeciesNet__HostRoot": "D:\\CameraTraps" }
   }
   ```

   存檔後從系統匣完全結束 Claude Desktop 再重開。照片要用路徑提供，直接貼進對話的圖片工具讀不到。

   其他 MCP client 用同樣的指令和環境變數。

之後就能直接問：「掃描 D:\CameraTraps\CAM03，台灣拍的，有哪些動物？」

SpeciesNet 不在 `localhost:8000` 時，設 `SpeciesNet__BaseUrl`。

## 範例 Client

兩個對話式 Client，接任何 OpenAI 相容的 LLM，會自己啟動 MCP server，只要先完成上面的第 1 步。

```bash
dotnet user-secrets set Chat:ApiKey <your key> --project samples/SpeciesNetMcp.Desktop   # 或設 OPENAI_API_KEY，兩個範例共用

dotnet run --project samples/SpeciesNetMcp.Desktop                       # 桌面版（Avalonia）
dotnet run --project samples/SpeciesNetMcp.Chat --launch-profile http    # 網頁版，開 http://localhost:5241
```

模型和端點改各自的 `appsettings.json`，例如 Ollama 把 `Chat:Endpoint` 設成 `http://localhost:11434/v1`。

## 已知限制

- 只用 CPU，一張照片約 5–10 秒。
- 只能辨識 `PHOTOS_DIR` 底下的照片；範例 Client 會把資料夾外的照片複製到 `PHOTOS_DIR/chat-uploads`，不會自動清除。
- `scan_folder` 會在照片資料夾寫入 CSV，資料夾必須可寫入；同一個資料夾不要同時掃描兩次。
- Linux 上畫框需要 fontconfig 和字型（`apt install libfontconfig1 fonts-dejavu-core`），沒有的話仍會回傳文字結果。

截圖中的範例照片取自 [SpeciesNet](https://github.com/google/cameratrapai) 的 test data（[Apache 2.0](https://www.apache.org/licenses/LICENSE-2.0)）。
