# Rà soát Core — scanning, rules, cleanup, safety guards, admin/elevation

Phạm vi: `src/HezbClean.Core/**` + `src/HezbClean.Elevated/Program.cs` + tests.
Trạng thái baseline: build 0 warning / 0 error, 14/14 tests pass (đã chạy lại sau khi có thay đổi).
Chế độ: chỉ-đọc (không sửa code; kết quả ghi vào file báo cáo này).

---

## 1. SafeRelocator.cs — move + junction

### [SafeRelocator.cs:50-75] Move thành công rồi mklink junction thất bại → dữ liệu đã dời nhưng báo "failed" và không có junction — **major**
- **Mô tả**: Nhánh cùng ổ (`sameVolume`) thực hiện `Directory.Move(source, destinationDirectory)` trước, rồi mới tạo junction bằng `cmd /c mklink /J`. Nếu lệnh mklink thất bại (một số môi trường hạn chế, antivirus chặn, cú pháp), phương thức trả về `MoveSummary(false, ...)` nhưng **source đã bị dời đi** — phần mềm trỏ vào đường dẫn cũ sẽ không tìm thấy dữ liệu, và UI báo lỗi trong khi thực tế dữ liệu đã rời chỗ. Không có cơ chế rollback hay tái tạo junction.
- **Gợi ý sửa**: Tạo junction trước khi move (mklink /J vào vị trí đích tạm rồi move), hoặc nếu mklink thất bại thì move ngược lại source (`Directory.Move` về chỗ cũ) trước khi trả failure; ít nhất ghi rõ trong kết quả rằng dữ liệu đã ở destination.

### [SafeRelocator.cs:124-128] `ShortHash` dùng `GetHashCode(StringComparison.OrdinalIgnoreCase)` — hash **không ổn định giữa các lần chạy** — **minor**
- **Mô tả**: `string.GetHashCode` trong .NET (Core) được randomize theo process vì lý do bảo mật. Tên thư mục đích `{folderName}-{ShortHash(source)}` sẽ **khác nhau giữa các lần chạy app** cho cùng một nguồn. Hệ quả: tên đích không xác định được trước, khó kiểm chứng/ghi log nhất quán; nếu user di chuyển cùng folder ở 2 lần khác nhau sẽ tạo 2 thư mục đích khác nhau.
- **Gợi ý sửa**: Dùng hash ổn định (SHA-256 cắt ngắn, hoặc `Path.GetRandomFileName()` nếu không cần ổn định), ví dụ:
```csharp
var sha = System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(source.ToUpperInvariant()));
return Convert.ToHexString(sha)[..8].ToLowerInvariant();
```

### [SafeRelocator.cs:37-41] Kiểm tra trùng đích (TOCTOU) trước khi tạo — **minor**
- `Directory.Exists(destinationDirectory)` kiểm tra một lần rồi `Directory.Move`/`robocopy` sau đó — cửa sổ cạnh tranh nhỏ. Hệ quả thấp (thư mục đích có hash 20-bit, xác suất trùng thấp), nhưng nên bọc move trong try/catch `IOException` và trả lỗi có ngữ cảnh.

---

## 2. RealCleanupExecutor.cs

### [RealCleanupExecutor.cs:491-521] `RunWin32Uninstall` — lệnh uninstall từ registry chạy qua `cmd /c` với `UseShellExecute=true` — **minor**
- **Mô tả**: `UninstallString`/`QuietUninstallString` từ registry được ghép thẳng vào `cmd.exe /c "{arguments}"`. Đã có guard (bắt buộc chứa `.exe` hoặc `msiexec`, chặn `\n`/`\r`), nhưng chuỗi từ registry có thể chứa `&` hoặc `|` (vd `"C:\Program Files\App\unins.exe" /SILENT & del ...`) — shell sẽ thực thi phần phía sau. Registry Uninstall là dữ liệu bán tin cậy (app khác ghi được vào HKCU).
- **Gợi ý sửa**: Parse lệnh thành executable + argument list và chạy trực tiếp qua `ProcessStartInfo` (không qua cmd), hoặc kiểm tra chuỗi chỉ chứa ký tự an toàn (chữ, số, dấu cách, `.`, `-`, `_`, `\`, `:`, `"`, `/`, dấu phẩy) trước khi chạy.

### [RealCleanupExecutor.cs:519-525] `WaitForFolderRemovalAsync` 60 giây rồi tự "xử lý" kết quả uninstall — **minor**
- **Mô tả**: Nếu `installLocation` vẫn còn sau 60s → ghi đè `result` thành failure; ngược lại nếu folder đã biến mất thì **ghi đè kết quả thất bại của uninstaller thành thành công** (`else if (!result.Success) result = new CommandResult(0, "")`). Uninstaller exit code ≠ 0 nhưng folder bị xóa (vd app tự xóa rồi trả code lỗi) bị coi là Done — có thể che giấu lỗi thật (vd lệnh không chạy được nhưng folder vốn đã không tồn tại từ trước).

### [RealCleanupExecutor.cs:536-558] `RunCommandAsync` catch-all nuốt `OperationCanceledException` — **major**
- **Mô tả**: `cancellationToken.ThrowIfCancellationRequested()` trong vòng `WaitForExit` ném OCE nhưng bị `catch (Exception)` nuốt, trả về `CommandResult(-1, ...)` → bước bị đánh dấu **Failed** thay vì hủy. Không nhất quán với vòng lặp chính (dòng 42 kiểm tra token và hủy đúng cách giữa các action). Người dùng hủy cleanup sẽ thấy "thất bại" thay vì "đã hủy".
- **Gợi ý sửa**: `catch (Exception ex) when (ex is not OperationCanceledException)` và re-throw OCE; hoặc bắt OCE riêng.

### [RealCleanupExecutor.cs:96-99] Phần trăm tiến trình chia cho 0 khi plan rỗng — **nit**
- `index * 100d / plan.Actions.Count` — nếu `plan.Actions.Count == 0` thì NaN (0/0). Không gây crash nhưng progress hiển thị NaN. Thêm guard `count == 0 ? 100 : ...`.

### [RealCleanupExecutor.cs:76-106] Một "windows" action chạy **toàn bộ** admin job (powercfg + disk cleanup + 2×dism + delete leftovers) — **minor**
- **Mô tả**: Cứ mỗi action category `windows` (RequiresAdmin) là `BuildWindowsAdminJob()` chạy đủ 5 operation nặng (DISM component cleanup có thể 45 phút), bất kể người dùng chỉ chọn 1 hạng mục. Plan có nhiều action windows → công việc lặp lại toàn bộ. `PowerCfgHibernateOff` còn **tắt hibernate toàn hệ thống** — thay đổi trạng thái hệ thống vĩnh viễn (xóa hỗ trợ ngủ đông) mà user có thể không lường trước khi chỉ muốn "dọn Windows".
- **Gợi ý sửa**: Chạy admin job một lần cho cả plan (gom các action windows); tách `PowerCfgHibernateOff` thành option riêng có xác nhận, hoặc bỏ nó khỏi job mặc định.

---

## 3. NativeScanService.cs

### [NativeScanService.cs:327-340] `NormalizeDrive` không xử lý đầu vào là path — **minor**
- `"H:\some\path"` → trimEnd bỏ `\` → `"H:\some\path"` không khớp nhánh `char.IsLetter` → trả về `"H:\SOME\PATH"` rồi `Directory.Exists(root)` false → scan trả về rỗng im lặng. Nếu UI/CLI truyền path thay vì drive letter, người dùng thấy scan "thành công" 0 kết quả. Nên chỉ nhận drive letter (`H:`/`H`) hoặc reject rõ ràng.

### [NativeScanService.cs:273-276] Recycle Bin / Windows.old trên ổ không-phải-hệ-thống được gắn `Safety=Keep` → **không bao giờ xuất hiện trong junk/total** — **minor (có thể là thiết kế)**
- **Mô tả**: `AddSpecialCategoryAsync` gắn `SafetyLevel.Keep` cho cả `$Recycle.Bin` và `Windows.old`, nên chúng bị lọc khỏi `TotalBytes` và không thể chọn dọn. Với Recycle Bin — một mục tiêu dọn chính trên ổ dữ liệu — việc giữ Keep có vẻ trái kỳ vọng (hiển thị để người dùng thấy nhưng không cho hành động). Nếu cố ý (chỉ cho phép move), nên thêm ghi chú UI; nếu không, đổi Recycle Bin sang Caution + action riêng.

### [NativeScanService.cs:36-45] Job trùng root giữa các rule → đếm trùng dung lượng — **nit**
- Nếu 2 rule khác nhau cùng trỏ một thư mục (vd browser cache nằm trong appdata root), categories được group theo rule nên cùng root xuất hiện 2 lần trong tổng `TotalBytes`. Hiện `ExpandRoots` chỉ Distinct trong từng rule, không cross-rule. Nên dedupe toàn cục theo path trước khi group.

### [FastScanner.cs:31-34] `FileName` giới hạn 260 ký tự (MAX_PATH) — **nit**
- Pattern không có tiền tố `\\?\` và struct dùng `SizeConst = 260`, nên các file/thư mục sâu hơn MAX_PATH bị bỏ qua im lặng (FindFirstFileExW fail). Với ổ dữ liệu nhiều file (node_modules, build), đây là nguyên nhân thiếu sót khi đo. Nếu muốn hỗ trợ long path: dùng `\\?\` prefix + `SizeConst = 32767`.

---

## 4. AppInventory.cs

### [AppInventory.cs:109-175] `DetectWin32Apps` chỉ đọc `HKCU\...\Uninstall` — **major (thiếu sót chức năng)**
- **Mô tả**: Phần lớn app Win32 cài machine-wide chỉ nằm ở `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall` (và node 32-bit `HKLM\...\Wow6432Node`). Chỉ đọc HKCU → danh sách app Win32 gần như rỗng trên máy thật; mục "apps" sẽ chỉ có app Store. Đây là khoảng trống chức năng lớn nhất của inventory.
- **Gợi ý sửa**: Thêm vòng lặp qua `Registry.LocalMachine` (2 view: 64-bit + 32-bit qua `RegistryView`) với guard `catch` giữ nguyên "never break a scan".

### [AppInventory.cs:158] `EstimatedSize` (KB) — app không khai báo size bị loại — **minor**
- `sizeKb <= 0 → continue` khiến nhiều app hợp lệ (không có `EstimatedSize`) biến mất khỏi danh sách. Cân nhắc giữ chúng với size 0 và hiển thị "không xác định", hoặc đo `InstallLocation` thực tế như nhánh Store.

---

## 5. Elevated Program.cs + AdminModels.cs

### [Program.cs:133-134] `PowerCfgHibernateOff` chạy trong mọi job "windows" — **major (tác dụng phụ hệ thống)**
- **Mô tả**: `powercfg /h off` tắt hibernation toàn hệ thống (xóa `hiberfil.sys`, mất khả năng ngủ đông + Fast Startup). Đây là thay đổi cấu hình hệ thống vĩnh viễn, không thể đảo ngược từ app, và không liên quan trực tiếp đến "dọn rác Windows". Người dùng chọn dọn `$WinREAgent` sẽ bất ngờ mất hibernate.
- **Gợi ý sửa**: Loại khỏi job mặc định hoặc đưa thành một action riêng có mô tả rõ + xác nhận; cân nhắc bật lại sau khi dọn xong nếu trước đó đang bật.

### [Program.cs:155-206] `RunProcess` — `stdoutTask.Result`/`stderrTask.Result` block, không kiểm tra hoàn tất đọc — **minor**
- Nếu tiến trình con (dism/cleanmgr) giữ pipe mở lâu sau khi thoát, `.Result` có thể treo; trong nhánh timeout đã `Kill` toàn cây nhưng không hủy task đọc. Rủi ro thấp với dism/cleanmgr, nhưng nên `await` task với timeout hoặc đọc sau khi kill.

### [Program.cs:208-242] `RunDiskCleanup` ghi đè `StateFlags0001` cho **toàn bộ** VolumeCaches rồi set 2 cho danh sách chọn — **minor**
- **Mô tả**: Set `StateFlags0001 = 0` cho *mọi* subkey của `VolumeCaches` (xóa cấu hình sagerun hiện có của user), rồi mới bật 9 mục mong muốn. Nếu user đã có sagerun:1 tùy chỉnh, nó bị phá. Cũng nên khôi phục flags sau khi chạy xong `cleanmgr /sagerun:1`.

### [AdminModels.cs:43-46] Validate job id: không chấp nhận dấu chấm — **nit**
- `JobId` chỉ cho `IsLetterOrDigit` + `-`/`_`. `"win-20261101-101530"` hợp lệ, nhưng id có `.` (ví dụ từ nguồn khác) bị từ chối. Không ảnh hưởng code hiện tại (id luôn tự sinh).

---

## 6. RuleCatalog.cs / ScanRule / DemoData / Models — xác nhận không có vấn đề nghiêm trọng

- `ExpandWildcards` xử lý wildcard một cấp đúng; `ExpandRoots` Distinct theo rule. Guard `Directory.Exists` lọc path không tồn tại tốt.
- Rule `dev` bao gồm `%USERPROFILE%\.nuget\packages` và `.m2\repository` với `Safety=Safe` — dữ liệu tái tạo được nhưng tốn thời gian tải lại; cân nhắc hạ xuống Caution (ý kiến sản phẩm, không phải bug).
- `DemoData.cs` — dữ liệu mẫu, dùng `roaming` đầy đủ (0 warning), không có vấn đề.
- Models: record immutable, không có vấn đề.

---

## Các rủi ro quan trọng nhất

1. **Move + junction không nguyên tử** (SafeRelocator.cs:50-75): dữ liệu đã dời nhưng junction thất bại → báo lỗi + đường dẫn cũ mất tích. Đây là lỗi an toàn dữ liệu nghiêm trọng nhất của tính năng relocate.
2. **`powercfg /h off` chạy ngầm trong mọi cleanup windows** (Elevated/Program.cs:133 + RealCleanupExecutor:214-229): thay đổi cấu hình hệ thống vĩnh viễn không được thông báo rõ.
3. **Cancellation bị nuốt thành "Failed"** (RealCleanupExecutor.cs:536-558 + ElevatedAdminRunner): hủy bỏ cleanup giữa chừng bị hiểu là thất bại thật, gây nhầm lẫn và không dừng kịp.
4. **Inventory Win32 chỉ đọc HKCU** (AppInventory.cs:114): mục "apps" thiếu gần hết app machine-wide → tính năng gỡ app gần như vô dụng trên máy thật.
5. **TOCTOU khi relocate + hash không ổn định** (SafeRelocator): tổng hợp rủi ro cạnh tranh và tên đích không xác định trước được.