# 05 — Dựng model kết cấu từ CAD

> 12/2026: CAD được đọc **ngoài Revit** (InnoCAD MCP + script trích xuất của repo `InnoCad-mcp`) thành dữ liệu sạch, rồi dựng bằng `propose_*_from_data`. Các tool đọc CAD trong Revit (`list_cad_sources`, `scan_cad_*`, `propose_grids|columns|walls|beams|piles` bản từ CAD, `analyze_cad`, `run_recognition`, `export_cad_case`) cùng `addin/Recognition`, `addin/Cad` đã bị xoá; xem lịch sử git nếu cần.

Mục tiêu: Claude dựng cột, dầm, vách, sàn, cọc từ bản vẽ CAD đã import/link vào Revit, có người duyệt trước mỗi lần ghi. Đã có **tầng + trục, cột, dầm, vách, sàn, cọc + đài**. Mọi thứ trừ cột chưa được thử trong Revit thật.

## Lõi kết cấu

Thuật toán quét CAD và đặt phần tử nằm trong `addin/StructuralCore/`. Lõi được chép từ repo `RevitAddinManager` (`Tools/_Shared/StructuralCore/`, commit `f2db0d5`) và từ nay được duy trì riêng ở đây. Các hot tool WPF bên `RevitAddinManager` giữ bản của chúng, nên sửa lõi ở repo này không ảnh hưởng tới chúng và ngược lại.

- Các file `.cs` của lõi được **biên dịch thẳng** vào DLL add-in, không tham chiếu DLL riêng.
- Các family chuẩn (`StructuralCore/Families/*.rfa`) được nhúng vào DLL dưới tên tài nguyên `Bimtech.StructuralCore.Families.<tên file>`.

| Thành phần lõi | Vai trò |
| --- | --- |
| `Cad/CadGeometry` | Hình chữ nhật xoay nhỏ nhất, convex hull, tên layer, vùng chữ nhật |
| `Columns/ColumnScanner` | Đọc đường bao cột theo layer từ một ImportInstance |
| `Columns/ColumnPlacer` | Gom nhóm theo kích thước, xem trước và thực hiện đặt cột / tạo Type |
| `Columns/ColumnTypeMatcher` | Khớp Type theo tham số b/h |
| `Beams/` | Ghép cặp line thành dầm, sửa line mồ côi, đọc tag từ Text, nối dầm tới cột, gom nhóm, xem trước + đặt |
| `Piles/` | Quét circle/đường bao, gán cọc vào đài, gom nhóm đường kính, xem trước + đặt cọc/đài, lớp lót, bắt tròn theo lưới, join (`PileWorkflow`) |
| `Common/PlacementModels` | Kết quả đặt dùng chung, đọc tham số kích thước của Type |
| `Families/DefaultFamilies` | Nạp family chuẩn công ty (cột, dầm, cọc) từ tài nguyên nhúng |

## Tầng và trục (đi qua cửa sổ duyệt)

Tầng và trục dùng khuôn propose / duyệt / commit của [04](04-architecture.md) như mọi loại khác. Việc chia làm hai vòng vì trục được đọc từ CAD, mà propose không được ghi nên không thể nhập CAD trước để đọc thử.

```mermaid
flowchart LR
    A[propose_levels] -->|duyệt + commit_plan| B[propose_grids_from_data]
    B -->|duyệt + commit_plan| C[propose_*_from_data]
```

0. (Tuỳ chọn) `suggest_levels_from_folder` với thư mục DWG: đọc **tên file** (không mở bản vẽ) để đề xuất bảng tầng, ví dụ `KC-03 MB TANG 2 (+3.600).dwg` → Tầng 2, +3600 mm. Nhận Tầng N, Hầm N, Móng, Tầng trệt, Tầng lửng, Sân thượng, Mái, Tum; cao độ theo mét (`+3.600`, `-1,500`, `±0.000`, `COS 7.20`). Số hiệu bản vẽ kiểu `KC-2.01` không bị đọc thành cao độ. Mặt cắt, chi tiết, bố trí thép được liệt kê riêng; mặt bằng điển hình không có tên tầng. Không đoán: thiếu tên hoặc cao độ thì để trống để hỏi người dùng. Có cảnh báo khi một tầng có nhiều file, thứ tự tên ngược thứ tự cao độ, hoặc chiều cao tầng bất thường.
1. `propose_levels` với danh sách `{ name, elevationMm, cadFile?, mode?, cadUnit? }`, cùng `viewTemplate?`, `scale?` cho các plan mới. Mỗi tầng là một mục `create_level`: tạo Level (hoặc dùng lại Level cùng tên, cùng cao độ), tạo Structural Plan `KC - <tên>` nếu chưa có, nhập hoặc link DWG vào plan đó tại gốc toạ độ. Không có `cadFile` thì chỉ tạo Level + plan. Tầng đã đủ và không có `cadFile` bị bỏ qua.
   - **Đối chiếu theo cao độ:** không có Level cùng tên nhưng có đúng một Level khác tên ở cùng cao độ (thường là `Level 1` của template) thì **đổi tên** Level đó thay vì tạo Level trùng cao độ; plan của nó mang tên cũ của Level (tên Revit tự đặt) cũng đổi theo thành `KC - <tên>`. Muốn giữ tên cũ thì bỏ mục đó trong cửa sổ duyệt.
   - Thành `blocked`: tên có ký tự Revit cấm (`\ : { } [ ] | ; < > ? ` ~`), thiếu file DWG, Level cùng tên nhưng khác cao độ, nhiều Level khác tên ở cùng cao độ, nhiều tầng trong danh sách cùng tên hoặc cùng cao độ, model không có loại view Structural Plan.
   - Chỉ ghi chú (vẫn duyệt được): Level đã có; Level sẽ được đổi tên; tên `KC - <tên>` đã bị view khác dùng nên plan mới thành `KC - <tên> (2)`; plan đã có CAD cùng tên file (nhập nữa sẽ thành 2 bản).
   - Tên plan hiện trong cửa sổ duyệt là đúng tên sẽ tạo.
   - **Chiều cao tầng** giữa hai tầng liên tiếp ngoài khoảng 2–8 m được ghi chú (thường là gõ nhầm, ví dụ 36000 thay vì 3600).
   - **Project Base Point** dời cao độ: mỗi mục có ghi chú "mốc cao độ chưa kiểm chứng" cho tới khi thử xong (docs/08, phần 2).
   - **Đơn vị DWG** (`cadUnit`): mặc định mm; `m`, `cm`, hoặc `auto` (theo file). Sau khi nhập, kết quả commit của mỗi mục có `cadSizeMm`; CAD rộng dưới 2 m hoặc trên 2 km có `cadWarning` (thường do sai đơn vị), khi đó Ctrl+Z rồi propose lại với `cadUnit` khác.
   - **View template và tỉ lệ** (`viewTemplate` là tên template Structural Plan, `scale` ví dụ 100): chỉ áp cho plan mới tạo. Sai tên template thì lỗi kèm danh sách template có trong model.
   - **Level thừa**: level không có phần tử nào phụ thuộc ngoài các view của chính nó, không view nào nằm trên sheet hay đang mở, và không được giữ hoặc đổi tên trong kế hoạch, được đề xuất xoá thành mục `D1`, `D2`... **mặc định Bỏ**; người dùng duyệt mục đó thì mới xoá (kèm các view của nó). Lúc commit kiểm tra lại, có gì phụ thuộc thì không xoá. Tắt bằng `proposeLevelCleanup: false`.
2. Người dùng duyệt trong Revit → `get_plan_status` → `commit_plan`. Mỗi tầng một Transaction, cả lượt một Ctrl+Z.
`GridBuilder` (lõi cũ, chỉ theo tên layer) vẫn dùng cho tool WPF qua `LevelSetup.ApplyRow`, không còn dùng trong MCP.

## Trục từ dữ liệu sạch (không cần CAD import)

Hướng thay thế cho việc import CAD vào Revit: CAD được đọc **bên ngoài Revit** bởi bộ trích xuất (hiện là dự án Python `261107_InnoCad-mcp`, sau này chuyển vào add-in). Kết quả là file `<tên>_grid.json` theo chuẩn `grid/1.0`, đã kiểm tra dim, dãy tên, đơn vị, kèm handle CAD và quyết định của người dùng (`_fix.json`). Revit chỉ còn **dựng**.

`propose_grids_from_data(dataPath)`:

1. Đọc và kiểm tra file (`addin/Data/GridDataReader`): sai `schema` (khác `grid/1.x`), đơn vị khác mm, hệ trục xoay → từ chối, không đoán.
2. Mỗi trục một mục `create_grid` (`addin/Data/GridDataPlanner`) — nên cửa sổ duyệt, nét cam xem trước và `commit_plan` dùng chung. Gốc dữ liệu (`meta.origin`, vd A-1) trùng Project Base Point.
3. Trục chưa có tên, trùng tên trong dữ liệu, hoặc tên đã có trong model → **Blocked**. Dữ liệu qua tự kiểm tra (`stats.self_check`) → độ tin cậy 90% (tự duyệt); không qua/không có → 40% (phải xem).
4. Truy vết: file kế hoạch giữ handle CAD, file nguồn và hash của từng trục cùng `gridId` đã tạo. Grid của Revit **không có** Comments/Mark (đã kiểm chứng), nên `CreateGridAction` trả `commented: false`; muốn lưu trên chính phần tử thì cần Extensible Storage (chưa làm).
5. Mục cuối `X1` căn phạm vi trục/level như `propose_levels`.

Không có CAD trong model nên không có mục dời CAD. Muốn có nền để nhìn, link DWG rồi dời theo `meta.origin_cad` (dời chính xác, không cần khớp nét) — chưa tự động.

Phần đọc và lập mục không dùng Revit API, có kiểm thử trong `tests/Bimtech.RevitMcp.Planning.Tests/GridDataTests.cs` với file thật `Data/MB_KC_Tang2_grid.json` (17 trục).

## Cột từ dữ liệu sạch (không cần CAD import)

`propose_columns_from_data(dataPath)` đọc `<tên>_column.json` (chuẩn `column/1.x`) do bộ trích xuất bên ngoài sinh ra. Toạ độ cột tính **từ gốc lưới** của `grid/1.0`, nên phải dựng trục bằng `propose_grids_from_data` trước.

1. Đọc và kiểm tra (`addin/Data/ColumnDataReader`): sai `schema`, đơn vị khác mm, góc lệch 0/90 quá 0,01°, kích thước ≤ 0 thì từ chối. Sai số nhỏ của CAD được nắn và báo (`adjustments`, một dòng lý do trong mục): góc lệch ≤ 0,01° (theo mod 180) tính là 0/90; trong một tên type, kích thước lệch ≤ 1 mm so với kích thước thiết kế lấy kích thước thiết kế. Kích thước thiết kế: bảng `types` (`[type, shape, b, h, d, count]`) → tên type (`C300x600`, `D1300`) → trung vị làm tròn mm. Lệch > 1 mm thì vẫn từ chối ("mixes shapes or sizes").
2. **Kiểm tra gốc:** hai trục của `meta.origin` (vd `A` và `1`) phải đi qua Project Base Point (sai số 1 mm). Nếu lệch hoặc thiếu trục, mọi mục còn 40% (phải xem) kèm lý do. Nếu không kiểm tra, cột sẽ lệch cả loạt.
3. **Level:** `baseLevelId` / `topLevelId`, hoặc theo tên `meta.level.base`; đỉnh `next` = level kế trên theo cao độ.
4. **Mỗi loại một mục** `create_columns` (`addin/Data/ColumnDataPlanner`): `angleDeg = 0`, `lengthMm` theo X, `widthMm` theo Y; `ColumnPlacer` tự xoay Type b×h cho khớp.
5. **Loại cột:** `visible` dựng; `planted` (cột cấy) là mục riêng `K-<type>-cay`, luôn phải xem; `hidden` không dựng, chỉ liệt kê; không rõ loại thì phải xem.
6. **Type:** `types` (ID hoặc `"new"`) → Type mà **tầng dưới** đã dùng cho cùng tên cấu kiện (`BTC-TenCauKien` của cột có level đỉnh = level đáy đang dựng), nếu đúng kích thước → Type có sẵn đúng b/h (family vuông chỉ có `b` như `M_Concrete-Square-Column` tính khi b = h; nhận theo tên family có `square`/`vuong`, nên family đó không bị coi là cột tròn) → Type b×h mới trong `templateFamilyId` hoặc `BTC-CotCN_BeTong` → Blocked. Mục sắp tạo Type mới có độ tin cậy 45% (phải xem); dùng Type có sẵn và dữ liệu đã kiểm tra thì 90% (tự duyệt).
7. Cột đã có trong model tại đó (mọi family, cùng khoảng cao độ) bỏ qua lúc propose và lúc commit.
8. **Cột tròn (`column/1.1`):** thêm các cột không bắt buộc `shape` (`rect` | `round`), `d` (đường kính; khi đó `b`, `h`, `rotation_deg` để `null`) và `name` (tên cấu kiện). Một tên type chỉ một hình dạng, một kích thước, sai thì từ chối file. Type cột tròn = Type có `b` (đường kính) mà **không có** `h` (như `M_Concrete-Round-Column` của Revit): `types` → Type tròn có sẵn đúng đường kính → Type `D<d>` tạo trong `templateRoundFamilyId` hoặc `BTC-CotTron_BeTong` (`load_default_family kind=round_column`) → Blocked. Mục có params `shape: "round"`, `diameterMm`.
9. **Tên cấu kiện** (`name`) ghi vào tham số dự án `BTC-TenCauKien` (quy tắc dựng model công ty, PL3), **không ghi Mark** (Mark phải duy nhất). Model chưa có tham số đó thì commit vẫn dựng cột và trả `warnings`.

10. **`dryRun: true`:** chỉ kiểm tra, không tạo plan, không mở cửa sổ duyệt: trả từng nhóm (Type, số cột, Blocked kèm lý do). Dùng trước khi chưa chắc Type để không phải huỷ plan đang chờ duyệt.

Ảnh chụp cột trước/sau QC: command set `columns/snapshot` (`send_code script="columns/snapshot" args={label, levels, outPath}`), ghi JSON + CSV khoá UniqueId. So trước/sau QC: `columns/compare` (`args={beforePath, afterPath, outPath}`), cùng dạng kết quả với `beams/compare`.

Kết quả trả về kèm `adjustments`, `dataIssues`, `emptyCrossings`, `hidden`, `wallLikeLeftForWalls` (đường bao giống vách để bước vách). Phần đọc và lập mục không dùng Revit API, có kiểm thử trong `tests/Bimtech.RevitMcp.Planning.Tests/ColumnDataTests.cs` với file thật `Data/MB_KC_Tang2_column.json` (51 cột).

## Vách từ dữ liệu sạch (không cần CAD import)

`propose_walls_from_data(dataPath)` đọc `<tên>_wall.json` (chuẩn `wall/1.0`). Bộ trích xuất đọc bản vẽ **trực tiếp qua InnoCAD**, tách đường bao bê tông thành các đoạn vách thẳng (đường tim + bề dày) và kéo đầu vách tới tim vách giao.

1. Đọc và kiểm tra (`addin/Data/WallDataReader`): sai `schema`, đơn vị khác mm, bề dày ≤ 0, đoạn dài 0 thì từ chối. Đọc thêm bảng `outlines` để biết **đường bao nào tách chưa khớp diện tích**; chỉ đoạn thuộc đường bao đó phải xem, không hạ cả file.
2. **Kiểm tra gốc** và **level**: dùng chung `Commands/Structural/DataPlacement` với cột.
3. **Mỗi loại bề dày một mục** `create_walls` (`addin/Data/WallDataPlanner`): `lines [[x0, y0, x1, y1]]` theo toạ độ model, `thicknessMm`, level. Đoạn có cờ (`sliver`, `odd_thickness`, `overlaps_column`) hoặc thuộc đường bao chưa khớp vào mục `W-<type>-xem` (40%).
4. **Type:** `types` (ID hoặc `"new"`) → Basic Wall đúng bề dày (`WallTypes`) → `BTC-VachKC_<b>` tạo mới lúc ghi từ `templateTypeId` hoặc Type bê tông gần nhất → Blocked. Mục sẽ tạo Type mới có độ tin cậy 45%, Type có sẵn 90%.
5. Lúc ghi, `WallPlacer` bỏ phần tim vách đã có vách.
6. **Cửa (wall/1.1):** khe trên bản vẽ là cửa thang máy/thang bộ (vách bị cắt tại cao độ cửa nên không hatch) đã được bộ trích xuất lấp thành **vách liền** và ghi vào bảng `openings`. Mục duyệt mang `openings [[x0, y0, x1, y1, sill, head]]`; sau khi dựng vách, `WallOpenings` khoét **lỗ chữ nhật** (`NewOpening`) trên vách chứa nó, từ chân vách + sill tới head. Phần vách trên cửa (lanh tô) có sẵn. Cửa chưa có chiều cao thì vách vẫn liền nhưng không khoét, mục ghi lý do.

Kiểm thử: `tests/Bimtech.RevitMcp.Planning.Tests/WallDataTests.cs` với file thật `Data/MB_KC_Tang2_wall.json` (26 đoạn).

## Dầm từ dữ liệu sạch (không cần CAD import)

`propose_beams_from_data(dataPath)` đọc `<tên>_beam.json` (chuẩn `beam/1.0`). Bộ trích xuất đọc mặt bằng dầm **trực tiếp qua InnoCAD**: ghép cặp cạnh dầm (nét khuất, mép sàn liền nét, hai nét liền qua giếng thang), nối qua chỗ giao, cắt tại tâm cột, gắn tên dầm, kéo đầu dầm tới tâm cột / tim vách / tim dầm đỡ (gối lấy từ `_column.json`, `_wall.json`).

1. Đọc và kiểm tra (`addin/Data/BeamDataReader`): sai `schema`, đơn vị khác mm, b/h ≤ 0, dầm dài 0 thì từ chối. `b`/`h` được phép null (bản vẽ không ghi kích thước).
2. **Kiểm tra gốc** như cột; **level** = `levelId` hoặc `meta.level.base` theo tên (`DataPlacement.ResolveBaseLevel`); mặt dầm = level + `meta.top_offset_mm`.
3. **Mỗi loại b×h một mục** `create_beams` (`addin/Data/BeamDataPlanner`); mỗi dầm mang `mark` riêng = tên dầm trên bản vẽ (`CreateBeamsAction` ghi vào Mark, ưu tiên mark của từng dầm). Dầm có cờ (`width_mismatch`, `multi_label`, `inner_edge`) vào mục `B-<type>-xem` (40%).
4. **Không dựng:** dầm không có kích thước (`unsized`, trả về để hỏi người dùng) và dải không phải dầm (`small` = lỗ sàn, `beside_beam` = bậc sàn).
5. **Type:** `types` → Type dầm đúng b/h → Type b×h tạo trong `templateFamilyId` hoặc `BTC-DamCN_BeTong` → Blocked. Type có sẵn 90%, tạo mới 45%.
6. Lúc ghi, dầm trùng trục với dầm đã có bị bỏ qua.

Kiểm thử: `tests/Bimtech.RevitMcp.Planning.Tests/BeamDataTests.cs` với file thật `Data/MB_KC_Tang2_beam.json` (141 nhịp, 123 dựng được).

## Sàn từ dữ liệu sạch (không cần CAD import)

`propose_floors_from_data(dataPath)` đọc `<tên>_slab.json` (chuẩn `slab/1.x`; `1.1`: sàn chính + mỗi vùng hatch một sàn). Bộ trích xuất lấy **đường bao sàn** là mọi thứ mép sàn bao lấy (loang từ ngoài vào, nét liền, vách và cột chặn; nét khuất không chặn vì sàn chạy qua dầm) và **lỗ sàn** là các ô có dấu X (giếng thang máy, thang bộ, hộp kỹ thuật). Bề dày, cao độ lấy từ `_fix.json` vì bản vẽ không ghi.

1. Đọc và kiểm tra (`addin/Data/SlabDataReader`): sai `schema`, đơn vị khác mm, bề dày ≤ 0, đường bao dưới 3 điểm thì từ chối.
2. **Kiểm tra gốc** như cột; **level** = `levelId` hoặc `meta.level.base` theo tên; mặt sàn = level + `top_offset`.
3. **Mỗi sàn một mục** `create_floor` (`addin/Data/SlabDataPlanner`): `points` (vòng ngoài), `holes` (các vòng trong của file `1.1`: lỗ mở và sàn vùng nằm trong; file `1.0`: các lỗ) theo toạ độ model, `thicknessMm`, `comment` = "Vùng <mẫu hatch>" cho sàn vùng (ghi vào Comments, bản vẽ không ghi công năng: đổi Type sau). `CreateFloorAction` nhận `holes`, `thicknessMm`, `comment` (vẫn tương thích `propose_floors`).
4. Lỗ chạm mép sàn không khoét được (là phần khuyết của mép) → không đưa vào `holes`, trả `notCut`, mục còn 40%.
5. **Type:** `floorTypeId` → `BTC_SanKC_<bề dày>` có sẵn → tạo `BTC_SanKC_<bề dày>` lúc ghi từ Floor Type có cấu tạo lớp (`FloorDefaults.CreateCompanyTypeInTransaction`) → Blocked. Có sẵn 90%, tạo mới 45%.
6. Lúc ghi, `FloorPlacer` xoá lại sàn vừa tạo nếu chồng sàn đã có (báo `skipped`).

Kiểm thử: `tests/Bimtech.RevitMcp.Planning.Tests/SlabDataTests.cs` với file thật `Data/MB_KC_Tang2_slab.json` (1 sàn, 32 lỗ).

## Cọc và đài từ dữ liệu sạch (không cần CAD import)

`propose_piles_from_data(dataPath)` đọc `<tên>_pile.json` (chuẩn `pile/1.1`) và `<tên>_cap.json` cạnh nó (chuẩn `cap/1.0`; khác chỗ thì `capDataPath`). Bộ trích xuất đọc mặt bằng móng qua InnoCAD: cọc trong block đài (vị trí, đường kính, ký hiệu từ thuộc tính động), đường bao đài và đường bao **bê tông lót** vẽ trong bản vẽ, **bảng quy ước móng** cho bề dày và cao độ mặt đài theo hatch phủ. Chiều dài cọc, ngàm vào đài lấy từ `_fix.json` vì bản vẽ không ghi.

1. Đọc và kiểm tra (`addin/Data/PileDataReader`): sai `schema` (cọc `pile/1.0` chưa có cao độ), đơn vị khác mm, thiếu `length_mm` / `embed_mm`, bề dày ≤ 0, đường bao dưới 3 điểm thì từ chối; hai file khác ảnh chụp hay khác lưới thì ghi vào `dataIssues`.
2. **Kiểm tra gốc** như cột; **level** = `capLevelId` hoặc level ở cao độ mặt đài phổ biến nhất (MB_DaiMong: `Level 0` ở −650); mỗi đài lệch level tới mặt đài của nó (`capOffsetMm`, đài lõi −950).
3. **Mỗi đài một mục** `create_pile_cap` (`addin/Data/PileDataPlanner`): đường bao đài, Mark = tên đài, lót theo **đường bao lót vẽ trong bản vẽ** (`lotOutline`, mặt lót = đáy đài), các cọc với Mark = số hiệu cọc, Comments = ký hiệu bản vẽ (KN1…). Cọc có đỉnh trong dữ liệu khác đáy đài + ngàm thì **chặn** đài đó; cọc ngoài đài gom vào `P-NOCAP` (chặn).
4. **Cọc:** đặt tại đáy đài; family `BTC-CocTron_BeTong` có gốc chèn ở đáy đài, thân nhô lên `Minimum Embedment` và xuống `Depth` (tham số Type; `Length` không điều khiển hình). Type `D<d>_L<chiều dài>` với `Depth` = chiều dài − ngàm: dùng lại nếu đúng Diameter/Depth, chưa có thì tạo lúc ghi (`PileFoundationPlacer.ResolveOrCreateNamedPileType`), có mà sai thì chặn.
5. **Type đài:** Foundation Slab đúng bề dày (trừ Type lót) → tạo `BTC-DaiMong_<bề dày>` lúc ghi từ `BTC-DaiMong_1500` → chặn. **Type lót:** `lotFloorTypeId` → `BTC-BeTongLot_100`, bề dày phải bằng `lean_mm` của dữ liệu. Thiếu family hay Type: `load_default_family kind=pile` (hỏi người dùng trước). Có sẵn 90%, tạo mới 45%.
6. Join cọc với đài và lót của chính nó; đài, lót, cọc đã có ở đúng chỗ thì bỏ qua lúc ghi.

Kiểm thử: `tests/Bimtech.RevitMcp.Planning.Tests/PileDataTests.cs` với file thật `Data/MB_DaiMong_pile.json` + `_cap.json` (51 đài, 128 cọc).

## Type vách và sàn từ model

**Type vách** (dùng cho `propose_walls_from_data`):

Luật Revit-free `addin/StructuralCore/Walls/WallTypes.cs`, có kiểm thử:
   1. mục trong `types`: ID một Basic Wall Type, hoặc `"new"` để nhóm đó dùng Type công ty `BTC-VachKC_<b>` dù đã có Type khác cùng bề dày;
   2. `BTC-VachKC_<b>` đúng bề dày đó;
   3. Basic Wall **bê tông** lệch ≤ 1 mm: lớp Structure có vật liệu bê tông (class hoặc tên), hoặc tên Type có *bê tông / concrete / BTCT / vách*;
   4. không có thì tạo `BTC-VachKC_<b>` lúc commit, nhân bản từ `templateTypeId` (mặc định: Type `BTC-VachKC_` có sẵn, không thì Type bê tông, gần bề dày nhất).

   Type mẫu của template Revit (`CW 102-85-100p`, Brick, Masonry, Stud, Render, Block, Generic, Partition, gạch…) **không bao giờ** là `exactType`, dù đúng bề dày; nhiều nhất là `nearestType`. (Model 261016: nhóm w300 từng bị gán `CW 102-85-100p` dày 299 mm thay vì `BTC-VachKC_300`.) Các nhóm cùng bề dày dùng chung Type mới.
5. Lúc commit, phần tim đã có vách cùng trục bị trừ đi (kể cả vách vừa tạo ở mục trước), chỉ tạo đoạn còn thiếu ≥ 50 mm.

**Sàn:** `propose_floors` → duyệt → `commit_plan`. Sàn không đọc từ CAD mà từ **model**: tim dầm có Reference Level là tầng đó và tim vách thẳng cắt qua cao độ tầng (theo view), dò thành các ô kín; ô dưới 1 m² coi là lỗ mở. Vì vậy cần dựng dầm, vách trước.

- **Mỗi ô là một mục** `create_floor` (S1 ở góc trên trái, đọc như bản vẽ).
- Type: `floorTypeId` → `BTC_SanKC_150` → tạo `BTC_SanKC_150` (150 mm) lúc commit nếu chưa có.
- Ô có tâm nằm trong khung bao của sàn đã có được ghi chú "có thể trùng"; lúc commit, Revit kiểm tra giao nhau thật và ô chồng lên sàn cũ bị bỏ qua (ghi trong `result.skipped`), không tính là lỗi.

## Đổi Type phần tử đã dựng

`propose_change_type` → duyệt → `commit_plan`. Dùng khi phần tử đã dựng sai Type (trước đây phải dùng `send_code`).

- Tham số: `elementIds` (tối đa 1000) và `typeId` (Type đích). Vách cần Wall Type, phần tử family (cột, dầm…) cần Family Type **cùng category**; Type khác có category (sàn…) cũng được, miễn Revit cho phép (`Element.GetValidTypes`).
- **Mỗi Type hiện tại là một mục** `change_type`, cột Phần tử ghi `Walls · CW 102-85-100p → BTC-VachKC_300 (14)`. Vách đổi bề dày có ghi chú `Bề dày đổi 299 → 300 mm`.
- Phần tử đã đúng Type bị bỏ qua (`alreadyOfType`); phần tử khác category, không có Type hoặc Revit không cho đổi bị từ chối và liệt kê trong `refused` kèm lý do. Không còn phần tử nào đổi được thì báo lỗi.
- Lúc commit đổi Type từng phần tử (`ChangeTypeId`) trong Transaction của mục; phần tử đã bị xoá đếm vào `missing`, phần tử Revit từ chối chỉ lỗi riêng nó. Cả lượt một Ctrl+Z.
- Cách sắp xếp phần tử vào mục là luật Revit-free `addin/Commands/Elements/TypeChangeGroups.cs`, có kiểm thử.

## An toàn khi ghi

| Cơ chế | Tác dụng |
| --- | --- |
| `propose_*` chỉ đọc | Mọi thay đổi đi qua cửa sổ duyệt; chỉ `commit_plan` ghi, và chỉ những mục người dùng đã duyệt |
| `RequireWritableDocument()` | Từ chối family document, model chỉ đọc, hoặc khi Revit đang trong transaction khác (`-32006`) |
| `FailureGuard` | Cảnh báo Revit được ghi lại và bỏ qua; lỗi thì rollback và báo về — không có hộp thoại nào làm treo bridge |
| `TransactionGroup` | Mỗi lần ghi là một bước Undo; lỗi giữa chừng thì rollback toàn bộ |
| Chống trùng | Vị trí đã có cột cùng family, cùng khoảng cao độ, bị bỏ qua; chạy lại không tạo cột đôi |
| Giới hạn | Tối đa 5000 cột mỗi lần gọi |
| `undo_batch` | Không xóa Type/family còn được dùng (kể cả Type sàn móng); phần giữ lại vẫn gỡ được sau bằng cùng `batchId` |
| `WriteSession` | Khung chung của mọi lệnh ghi: FailureGuard + TransactionGroup + lưu batch |

`batchId` chỉ sống trong bộ nhớ của bridge (tối đa 20 mỗi loại) và gắn với document đã tạo ra chúng. Tắt bridge thì mất; khi đó dùng Ctrl+Z trong Revit.

## Thêm loại phần tử mới

Loại mới nên theo khuôn của tầng, trục, vách và sàn: lệnh `propose_*` chỉ đọc, phần ghi là các `IPlanAction` trong `addin/Planning/Actions/` (đăng ký ở `PlanActions.CreateDefault`), mỗi mục có `params.summary` để cửa sổ duyệt hiện một câu dễ đọc.

1. Nếu lõi chưa có loại đó: viết scanner/placer trong `addin/StructuralCore/<Loại>/`, không phụ thuộc UI (có thể tham khảo tool WPF bên `RevitAddinManager` nhưng không sửa repo đó). Thêm hàm `Plan*` xem trước cho mỗi thao tác ghi.
2. Thêm `Scan<Loại>Command` và `Place<Loại>Command` trong `addin/Commands/Structural/` theo mẫu cột/dầm: kết quả quét lưu bằng `context.Sessions.Add`, lần chạy thật bọc trong `WriteSession`.
3. Khai báo công cụ trong `server/src/tools/structural.ts`; `tests/contract.test.mjs` kiểm tra hai phía khớp tên.
