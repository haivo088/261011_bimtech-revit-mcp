namespace Bimtech.RevitMcp.Data;

// Vietnamese text shown to the reviewer for piles and caps from data. The only file of the pile data code with
// non-English text.
internal static class PileDataText
{
    public const string Summary = "Đài {0} ({1}) · dày {2:0} · mặt {3:0} · cọc {4}{5} · {6}";
    public const string Title = "Dựng {0} đài cọc ({1} cọc) tại {2} từ dữ liệu {3}";
    public const string LotShort = " · lót";
    public const string NoPilesShort = "không có";

    public const string FromData = "Từ dữ liệu {0} + {1} ({2}, ảnh chụp {3}, hash {4}), vị trí theo lưới {5}.";
    public const string PileRule = "Cọc dài {0:0} mm, ngàm vào đài {1:0} mm: đặt ở đáy đài, Depth = {2:0} mm.";
    public const string Top = "Mặt đài {0:0} = {1} lệch {2:0} mm; đáy đài {3:0} (theo bảng quy ước móng).";
    public const string PlainKind = "Đài loại thường (không hatch phủ).";
    public const string Kind = "Đài loại hatch {0} (theo bảng quy ước móng).";
    public const string NewCapType = "Sẽ tạo Type đài mới: kiểm tra cấu tạo lớp trước khi ghi.";
    public const string NewPileType = "Sẽ tạo Type cọc mới (Diameter, Depth, Minimum Embedment): kiểm tra trước khi ghi.";
    public const string Existing = "Đài hoặc cọc đã có ở đúng chỗ sẽ được bỏ qua lúc ghi.";
    public const string NoLean = "Bản vẽ không vẽ bê tông lót dưới đài này: không dựng lót.";
    public const string NoPiles = "Đài không có cọc nào trong dữ liệu.";
    public const string NoDiameter = "Cọc {0} ({1}) chưa có đường kính trong dữ liệu (thiếu thuộc tính động).";
    public const string TopMismatch = "Cọc {0}: đỉnh cọc trong dữ liệu {1} khác đáy đài + ngàm = {2:0}: chạy lại extract_pile sau extract_cap.";
    public const string NoCapSummary = "{0} cọc không thuộc đài nào trong dữ liệu";
    public const string NoCap = "Không biết cao độ của các cọc này vì không thuộc đài nào: {0}. Kiểm tra bản vẽ.";
    public const string NoCapName = "Cọc ngoài đài";

    public const string CapTypeExact = "Type đài {0}";
    public const string CapTypeNew = "tạo Type đài {0}";
    public const string NoCapTypeProblem = "Model chưa có Type Foundation Slab có cấu tạo lớp để tạo Type đài dày {0:0}: gọi load_default_family kind=pile.";
    public const string PileTypeExact = "Type cọc {0}";
    public const string PileTypeNew = "tạo Type cọc {0}";
    public const string NoPileFamilyProblem = "Model chưa có family cọc {0}: gọi load_default_family kind=pile.";
    public const string PileTypeMismatch = "Type cọc {0} đã có nhưng Diameter/Depth khác dữ liệu ({1:0}/{2:0} mm): đổi tên hoặc sửa Type.";
}
