# 07 — Bộ công cụ cho người phát triển

Bộ công cụ này chỉ dành cho người phát triển. Người dùng khác **không nhận** DLL của nó và server **không khai báo** các tool này, nên họ không thấy và không gọi được.

Mục đích: khám phá model bằng code tuỳ ý (`send_code`), rồi đóng gói việc lặp lại thành command set có tên và tham số.

## Các tool

| Tool | Làm gì |
| --- | --- |
| `send_code` | Biên dịch (Roslyn) và chạy C# trên model đang mở: một đoạn code mới (`code`) hoặc một script trong command set (`script` + `args`). `write=false` (mặc định): chạy trong `TransactionGroup` **luôn bị rollback**, model không bao giờ bị đổi. `write=true`: chạy thử rồi huỷ, sau đó mở **cửa sổ duyệt** với mục đích, kết quả chạy thử và toàn bộ code; chỉ `commit_plan` sau khi duyệt mới chạy thật (xem mục Send code). `FailureGuard` chặn hộp thoại; có chốt chặn treo và sập (xem bên dưới). Không chặn đọc/ghi file. |
| `command_set` | `list`: các bộ script trong `commandsets/`. `save`: lưu một đoạn code đã chạy tốt thành script có tên và tham số (phải biên dịch được). `history`: các lần `send_code` gần nhất, để nhận ra việc lặp lại. |

Đoạn code của `send_code` là thân của `static object Run(QueryContext ctx)`: có sẵn `doc`, `uidoc`, `view`, `ctx`; đã `using` System.Linq, Autodesk.Revit.DB và DB.Structure. Trả về object ẩn danh hoặc danh sách số/chuỗi, không trả phần tử Revit. `ctx.Print(x)` ghi log; `QueryContext.Mm(feet)`, `QueryContext.Feet(mm)` đổi đơn vị (hàm static, không gọi qua `ctx`); tham số đọc bằng `ctx.Str("x")`, `ctx.Num`, `ctx.Bool`, `ctx.Id`, `ctx.Strs`, `ctx.Ids`, `ctx.Has`.

```csharp
var cad = new FilteredElementCollector(doc).OfClass(typeof(ImportInstance)).First();
var styles = new Dictionary<string, int>();
foreach (var item in cad.get_Geometry(new Options { View = view }))
    if (item is GeometryInstance gi)
        foreach (var g in gi.GetInstanceGeometry())
        {
            var name = (doc.GetElement(g.GraphicsStyleId) as GraphicsStyle)?.GraphicsStyleCategory?.Name ?? "?";
            styles[name] = styles.GetValueOrDefault(name) + 1;
        }
return styles.OrderByDescending(s => s.Value);
```

## Send code và command set

Nơi giải quyết **trường hợp đặc biệt** mà chưa tool nào làm được, và nơi **đóng gói** những việc lặp lại.

```mermaid
flowchart LR
    A["send_code<br/>code mới"] -->|ghi lịch sử| H[logs/code-runs.jsonl]
    H -->|việc lặp lại 2–3 lần| S["command_set save<br/>commandsets/&lt;bộ&gt;/&lt;script&gt;"]
    S --> R["send_code script=bộ/script<br/>+ args"]
    R -->|ổn định, nhiều người cần| C["lệnh C# thật<br/>propose_* + test"]
```

**Ghi vào model (`write=true`)**, theo khuôn propose → duyệt → commit như các tool kết cấu:

1. Code chạy thử trong **một Transaction đang mở sẵn** (nên code không tự mở Transaction; SubTransaction thì được), Revit kiểm tra thay đổi, rồi toàn bộ bị **huỷ**. Kết quả: số phần tử tạo / sửa / xoá theo category, giá trị trả về, log.
2. Lỗi biên dịch, lỗi chạy, Revit từ chối thay đổi → trả lỗi, **không tạo kế hoạch**.
3. Chạy thử thành công → kế hoạch một mục `run_code` mở trong cửa sổ duyệt. Chọn dòng đó để xem **mục đích, kết quả chạy thử và toàn bộ code** ở khung dưới.
4. Duyệt → `commit_plan` chạy **đúng đoạn code đã duyệt** (kiểm bằng SHA-256; file kế hoạch bị sửa thì từ chối), trong một bước Ctrl+Z. Model đổi sau lúc chạy thử thì `commit_plan` từ chối, chạy thử lại.

**Command set** nằm ở `commandsets/` tại gốc repo (**được commit**, có lịch sử git). Mỗi bộ là một thư mục:

```
commandsets/family-tcvn/
  set.json               { "description": "Chuẩn hoá family theo TCVN" }
  rename-params.cs       code, đọc tham số bằng ctx.Str("prefix")...
  rename-params.json     { "description", "write": true,
                           "params": [{ "name": "prefix", "type": "string", "default": "BTC_" },
                                      { "name": "ids", "type": "elementId[]", "required": true }],
                           "notes": ["Dùng cho family cột 2026-10"] }
```

- Kiểu tham số: `string`, `number`, `boolean`, `elementId`, `string[]`, `elementId[]`. Tham số được kiểm tra trước khi chạy (thiếu, sai kiểu, tên lạ → lỗi), mặc định được điền sẵn.
- Script có `write: true` luôn đi qua cửa sổ duyệt; script chỉ đọc (ví dụ kiểm tra model) chạy ngay.
- Claude xem `command_set list` trước khi viết code mới; khi thấy cùng loại việc trong `command_set history` 2–3 lần, Claude **đề xuất** đóng gói (tên, tham số, mô tả) và chỉ lưu khi bạn đồng ý. Sau đó commit file bằng git như code thường.
- Lịch sử `logs/code-runs.jsonl` (gitignore; có thể chứa tên model): mỗi lần chạy thử, đọc, commit một dòng. Đổi chỗ bằng `BIMTECH_CODE_HISTORY`; thư mục command set bằng `BIMTECH_COMMANDSETS_DIR`.

### Chốt chặn treo và sập Revit

Đoạn code chạy trên luồng chính của Revit, và .NET không thể ngắt một luồng đang chạy. Nếu không có biện pháp gì, một vòng lặp vô hạn sẽ **treo Revit đến khi tắt hẳn**, còn đệ quy vô hạn gây **tràn stack**, lỗi mà .NET không bắt được, và **Revit sập** mất dữ liệu chưa lưu.

Vì vậy trước khi biên dịch, `devtools/QueryGuardInserter.cs` viết lại đoạn code để nó tự dừng được (`devtools/QueryGuard.cs`):

| Chèn vào | Tác dụng | Kết quả trả về |
| --- | --- | --- |
| `QueryGuard.Tick()` ở đầu **mọi vòng lặp** (`for`, `foreach`, `while`, `do`) | Quá `timeoutSeconds` (mặc định 30, tối đa 110) hoặc Claude ngừng chờ thì dừng | `stage: "timeout"` hoặc `"cancelled"` |
| `Enter()` / `try … finally Exit()` quanh **mọi hàm cục bộ, lambda, anonymous method** | Đếm độ sâu gọi hàm; quá 1000 tầng thì dừng trước khi tràn stack | `stage: "recursion"` |

Dù dừng kiểu nào, transaction vẫn rollback và Revit lấy lại quyền điều khiển. Lỗi biên dịch được đọc từ code gốc nên số dòng vẫn đúng. Lambda chuyển thành expression tree (`Expression<Func<…>>`) được giữ nguyên. `tests/Bimtech.RevitMcp.DevTools.Tests` chạy thật các vòng lặp và đệ quy vô hạn (9 kiểu vòng lặp, 5 kiểu đệ quy) để chứng minh chúng dừng đúng, và kiểm tra code bình thường vẫn cho cùng kết quả.

Những gì chốt chặn **không** dừng được:
- Một lệnh Revit API chạy lâu (ví dụ regenerate model lớn): không vô hạn, nhưng phải chờ nó xong.
- Vòng lặp nằm **bên trong thư viện** chứ không trong đoạn code, ví dụ `Enumerable.Repeat(0, int.MaxValue).ToList()`: chạy lâu và hết bộ nhớ.
- Lệnh chờ vô hạn có chủ ý (`Thread.Sleep(Timeout.Infinite)`, chờ khoá).

## Cách bật trên máy người phát triển

1. Build: `dotnet build Bimtech.RevitMcp.sln -c Release`.
2. Chép **thêm** vào thư mục add-in `%APPDATA%\Autodesk\Revit\Addins\2025\Bimtech.RevitMcp\` (cạnh `Bimtech.RevitMcp.Addin.dll`) mọi file trong `devtools/bin/Release/net8.0-windows/`: `Bimtech.RevitMcp.DevTools.dll`, `Microsoft.CodeAnalysis.dll`, `Microsoft.CodeAnalysis.CSharp.dll` (và `.pdb` nếu muốn). Không chép cho máy người dùng.
3. Trong cấu hình Claude Desktop, thêm `"BIMTECH_DEV": "1"` vào `env` của server `bimtech-revit-mcp`, rồi khởi động lại Claude Desktop.
4. Kiểm tra: `ping_revit` trả `devTools: "loaded"`. Nếu là `failed to load: ...` thì đọc lỗi; `not installed` nghĩa là DLL chưa nằm cạnh add-in.

Add-in nạp DLL dev trong một `AssemblyLoadContext` riêng (`addin/DevToolsLoader.cs`), nên Roslyn của bộ dev không xung đột với phiên bản Roslyn mà Revit hoặc add-in khác đã nạp; add-in và Revit API được dùng chung để kiểu `IRevitCommand` và kiểu Revit khớp nhau. DLL dev lỗi không bao giờ làm add-in ngừng chạy.

## Hướng dẫn từng bước cho lần thử đầu tiên

Chuẩn bị: một model thử (ví dụ `TEST.rvt`).

**Bước 1: Kiểm tra bộ dev đã nạp.** Sau khi cài theo mục trên, mở Revit, bật MCP Bridge, rồi nói với Claude:

> Dùng ping_revit và cho mình biết devTools đang ở trạng thái gì.

Phải thấy `loaded`. Nếu là `failed to load`, gửi nguyên thông báo lỗi để sửa.

**Bước 2: Thử `send_code` với một câu đơn giản.**

> Dùng send_code đếm số Level và số Grid trong model.

Nếu lỗi biên dịch, Claude sẽ thấy số dòng và tự sửa. Nếu lỗi nạp Roslyn, đây là chỗ cần báo lại.

## Điều chưa kiểm chứng

Tất cả mới được build và test ngoài Revit. Cần thử trên Revit thật:

- Roslyn chạy được trong tiến trình Revit 2025 và nạp đúng trong `AssemblyLoadContext` riêng.
- `send_code write=true`: đếm thay đổi qua `DocumentChanged` khi chạy thử bên trong `TransactionGroup` rồi rollback; khung code trong cửa sổ duyệt; `commit_plan` chạy code không có `uidoc` (null) trong Transaction của bộ ghi.
