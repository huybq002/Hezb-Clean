# Rà soát khu vực Services — src/HezbClean.App/Services/

Phạm vi: `AppPaths.cs`, `ElevatedAdminRunner.cs`, `ReportExporter.cs`, `ScanLog.cs`, `SettingsService.cs`.
Chế độ: chỉ-đọc, không sửa file, không chạy `dotnet build`.
Mức độ: **critical** / **major** / **minor** / **nit**.

Tổng quan: không phát hiện lỗi **critical**. Có 4 lỗi **major** (đường dẫn root cứng `H:\` kèm `EnsureCreated` không bọc ngoại lệ; catch-all nuốt `OperationCanceledException` trong `ElevatedAdminRunner`; ghi `settings.json` không nguyên tử và không bắt ngoại lệ). Các lỗi còn lại là minor/nit. **Không phát hiện rò rỉ process hoặc file handle** (xem mục cuối).

---

## 1. AppPaths.cs

### [AppPaths.cs:7] — Root đường dẫn cứng `H:\HezbClean` — **major**
- **Mô tả**: `Root` được hardcode thành `@"H:\HezbClean"`. Mọi đường dẫn (Data, Logs, Temp, Reports, SettingsFile) đều dựa trên ổ `H:`. Nếu ứng dụng chạy trên máy không có ổ `H:` (phân bố drive letter khác, máy chỉ có `C:`), `Directory.CreateDirectory` ném ngoại lệ và toàn bộ Services không hoạt động được — đặc biệt nghiêm trọng vì đây là ứng dụng dọn dẹp ổ đĩa, có thể được cài trên máy khác.
- **Gợi ý sửa**: Dùng `Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)` (hoặc `ApplicationData`) ghép với tên ứng dụng, hoặc cấu hình root qua settings; ít nhất nên kiểm tra `Directory.Exists("H:\\")` và fallback về `%LOCALAPPDATA%`.

### [AppPaths.cs:15-20] — `EnsureCreated` không bọc ngoại lệ — **major**
- **Mô tả**: Vòng lặp `Directory.CreateDirectory` không nằm trong `try/catch`. Khi root không tồn tại/không có quyền (vd ổ `H:` mất), ngoại lệ `IOException`/`UnauthorizedAccessException` lan ra. Các caller không bảo vệ: `ElevatedAdminRunner.RunAsync` dòng 15, `ReportExporter.NextPath` dòng 81, `SettingsService.Save` dòng 35 → ngoại lệ không được xử lý ở những đường gọi này.
- **Gợi ý sửa**: Bọc thân `EnsureCreated` trong `try/catch` và ném lỗi có ngữ cảnh (hoặc trả về bool thành công), và/hoặc để mỗi caller tự xử lý ngoại lệ IO một cách nhất quán.

### [AppPaths.cs:22-23] — Đổi biến môi trường `TEMP`/`TMP` toàn process — **minor**
- **Mô tả**: `EnsureCreated` set `TEMP`/`TMP` về `H:\HezbClean\temp` với `EnvironmentVariableTarget.Process`. Đây là side-effect toàn process trong một hàm tên là "EnsureCreated": ảnh hưởng đến mọi code khác trong process đọc `%TEMP%` (kể cả code của bên thứ ba, thư viện .NET dùng temp). Nếu `H:` không tồn tại, các thư viện dùng `%TEMP%` sẽ ghi vào thư mục không tồn tại và tự lỗi. Ngoài ra, đặt temp ngay trên ổ bị dọn dẹp có thể khiến chính công cụ ghi vào vùng nó quét/xóa.
- **Gợi ý sửa**: Chỉ set `TEMP`/`TMP` khi thực sự cần (vd chuyển hướng temp của chính tiến trình dọn dẹp tạm thời), kèm kiểm tra thư mục tồn tại; hoặc bỏ side-effect này và dùng `Path.GetTempPath()` mặc định.

---

## 2. ElevatedAdminRunner.cs

### [ElevatedAdminRunner.cs:77-80] — Catch-all nuốt `OperationCanceledException` — **major**
- **Mô tả**: `File.ReadAllTextAsync(resultPath, cancellationToken)` được bọc trong `catch { }` không tham số. Khi token bị hủy trong lúc đọc file kết quả, `OperationCanceledException` bị nuốt và phương thức trả về `AdminJobResult` **failure** ("helper produced no result") thay vì lan truyền sự hủy bỏ. Điều này mâu thuẫn với dòng 58, nơi `WaitForExitAsync(cancellationToken)` lại lan truyền OCE đúng chuẩn — hành vi hủy bỏ không nhất quán: một số đường hủy báo "cancelled", đường này báo "thất bại thật".
- **Gợi ý sửa**: Bắt riêng `OperationCanceledException` và re-throw (`throw;`), chỉ nuốt `IOException`/`JsonException`; hoặc dùng `catch (Exception ex) when (ex is not OperationCanceledException)`.

### [ElevatedAdminRunner.cs:58] — Không timeout khi chờ helper; helper vẫn chạy khi bị hủy — **minor**
- **Mô tả**: `WaitForExitAsync(cancellationToken)` không có timeout — nếu `HezbClean.Elevated.exe` treo (hộp thoại UAC treo, helper crash-loop), `RunAsync` treo vô hạn trừ khi user hủy. Khi token hủy, OCE lan truyền nhưng tiến trình helper vẫn tiếp tục chạy và có thể ghi `result.json` dở dang cho lần chạy sau phải tự dọn (đã có cleanup best-effort ở dòng 24-32, nên rủi ro thấp).
- **Gợi ý sửa**: Thêm timeout (vd `CancellationTokenSource.CreateLinkedTokenSource(cancellationToken)` + `CancelAfter(...)`); khi hủy nên `process.Kill(entireProcessTree: true)` nếu còn chạy, rồi mới re-throw.

### [ElevatedAdminRunner.cs:15] — `EnsureCreated` ngoài try — **major**
- **Mô tả**: `AppPaths.EnsureCreated()` (dòng 15) và `Directory.CreateDirectory(jobsDirectory)` (dòng 17) nằm ngoài `try/catch` — ngoại lệ IO lan ra caller không được xử lý (cùng gốc với [AppPaths.cs:15-20]). Với root cứng `H:\`, đây là đường gây crash trực tiếp khi ổ không tồn tại.
- **Gợi ý sửa**: Đưa vào trong khối try hoặc xử lý ở một nơi thống nhất (xem AppPaths).

### [ElevatedAdminRunner.cs:50] — Quoting argument đường dẫn job — **nit**
- **Mô tả**: `Arguments = $"\"{jobPath}\""` chỉ bọc cặp nháy kép; nếu `AppPaths.Root` chứa ký tự `"` thì argument vỡ. Tên file dùng GUID nên rủi ro thực tế rất thấp.
- **Gợi ý sửa**: Dùng `ProcessStartInfo.ArgumentList.Add(jobPath)` (chỉ áp dụng khi `UseShellExecute = false`; với `runas`/`ShellExecute`, có thể dùng `Environment.CommandLine`-style quoting chuẩn).

---

## 3. ReportExporter.cs

### [ReportExporter.cs:82] — Tên file theo giây — trùng tên ghi đè — **minor**
- **Mô tả**: `$"HezbClean-{DateTime.Now:yyyyMMdd-HHmmss}.{extension}"` — hai lần export cùng loại trong cùng một giây sẽ ghi đè lẫn nhau, mất dữ liệu báo cáo. `DateTime.Now` cũng không an toàn khi đồng hồ bị chỉnh lui.
- **Gợi ý sửa**: Thêm phần tăng dần hoặc GUID ngắn (`Path.GetRandomFileName()`), hoặc kiểm tra tồn tại và thêm hậu tố `-1`, `-2`…; dùng `DateTime.UtcNow` hoặc giữ local nhưng có hậu tố.

### [ReportExporter.cs:68-71] — Chuỗi tiếng Việt hardcode trong HTML export — **minor**
- **Mô tả**: Template HTML chứa văn bản UI cứng ("Thời gian:", "Đã hoàn tất … mục", "Hành động", "Dung lượng", "Trạng thái") bất kể ngôn ngữ ứng dụng đang chọn — báo cáo xuất ra không tôn trọng locale (trái với mục tiêu bản địa hóa của dự án, dù khu vực này không phải Infrastructure/LocalizationService).
- **Gợi ý sửa**: Đưa các nhãn này vào resource (Strings.en.xaml / Strings.vi.xaml) và tra cứu qua `LocalizationService` khi render, hoặc chấp nhận template song ngữ cố định.

### [ReportExporter.cs:85] — `Escape` CSV chỉ thoát dấu nháy, không thoát dấu phẩy/xuống dòng — **minor**
- **Mô tả**: `Escape` chỉ thay `"` thành `""` và bọc nháy kép. Nếu `TitleKey` chứa dấu phẩy hoặc ký tự xuống dòng, file CSV vỡ cột khi mở bằng Excel. Thêm nữa, header "Action,SizeBytes,…" và dữ liệu dùng cùng delimiter nên dữ liệu chứa `,` sẽ sai.
- **Gợi ý sửa**: Thoát `,` và `\r`/`\n` (chuẩn RFC 4180), hoặc đổi sang delimiter tab, hoặc dùng thư viện CSV.

### [ReportExporter.cs:18, 53, 69] — Format số theo culture mặc định — **nit**
- **Mô tả**: `{step.Bytes / 1024d / …:0.00}` dùng culture hiện tại của thread; ở locale dùng dấu phẩy thập phân (vd vi-VN hiển thị "1,50" nhưng một số locale khác), giá trị trong CSV/HTML có thể đổi định dạng không mong muốn — đặc biệt với CSV, dấu phẩy thập phân trùng delimiter làm vỡ cột.
- **Gợi ý sửa**: Truyền `CultureInfo.InvariantCulture` cho các phép format dữ liệu (`string.Format(InvariantCulture, "{0:0.00}", …)`), chỉ giữ local cho nhãn ngày giờ hiển thị.

### [ReportExporter.cs:18, 35-42] — Giả định `TitleKey`/`MessageKey`/`Steps` không null — **nit**
- **Mô tả**: `.Select(s => s.TitleKey)` và `Escape(step.TitleKey)` giả định không null; nếu model cho phép null (không kiểm chứng được ở đây vì model nằm ngoài khu vực), sẽ ném NRE khi export.
- **Gợi ý sửa**: Dùng `?.`/`?? ""` hoặc xác nhận model không-null.

---

## 4. ScanLog.cs

### [ScanLog.cs:14] — Tên file log theo giây — ghi đè trong cùng giây — **minor**
- **Mô tả**: `scan-{DateTime.Now:yyyyMMdd-HHmmss}.log` — hai lần scan trong cùng một giây ghi đè log cũ, mất dữ liệu trace.
- **Gợi ý sửa**: Thêm hậu tố tăng dần hoặc millisecond (`fff`), hoặc dùng timestamp từ lúc bắt đầu scan.

### [ScanLog.cs:19-20] — TSV không thoát `Path` — **nit**
- **Mô tả**: Ghi tab-delimited nhưng `category.Path` không được thoát; đường dẫn chứa tab/xuống dòng sẽ làm vỡ cột khi phân tích log bằng tool.
- **Gợi ý sửa**: Thoát ký tự điều khiển trong `Path`, hoặc dùng JSON-lines (`System.Text.Json`) cho log.

### [ScanLog.cs:25-28] — Nuốt im lặng mọi ngoại lệ — **nit**
- **Mô tả**: `catch { }` không ghi chú gì — đúng chủ đích ("logging must never break a scan") nhưng khi thất bại (ổ `H:` mất, không quyền) sẽ không có bất kỳ dấu vết nào, khó debug. Đây là lỗi cùng gốc với AppPaths:7 (đường dẫn cứng).
- **Gợi ý sửa**: Giữ nguyên thiết kế nhưng cân nhắc ghi lỗi vào `Debug.WriteLine`/EventLog/Trace nguồn khác.

---

## 5. SettingsService.cs

### [SettingsService.cs:33-38] — `Save` không nguyên tử, không bắt ngoại lệ — **major**
- **Mô tả**: Ghi trực tiếp vào `SettingsFile` bằng `File.WriteAllText`. Nếu process bị kill/crash giữa chừng hoặc đĩa đầy, `settings.json` có thể bị hỏng; `Load` (dòng 27-30) lại nuốt lỗi và trả về `new AppSettings()` → người dùng mất toàn bộ cài đặt mà không hề được báo. Ngoài ra `Save` không có `try/catch`: ngoại lệ IO lan thẳng lên caller (ViewModel) — không có fallback nào.
- **Gợi ý sửa**: Ghi vào file tạm rồi `File.Replace`/`File.Move` (atomic rename); bọc `Save` với xử lý lỗi có thông báo cho người dùng thay vì để crash im lặng.

### [SettingsService.cs:14-30] — `Load` nuốt mọi ngoại lệ, trả defaults im lặng — **minor**
- **Mô tả**: `catch { return new AppSettings(); }` nuốt cả lỗi IO lẫn lỗi JSON hỏng. Setting bị hỏng (do lỗi ở trên hoặc do user sửa tay) sẽ âm thầm reset về mặc định — không có log, không có thông báo.
- **Gợi ý sửa**: Phân biệt "file chưa tồn tại" (trả defaults đúng) với "file hỏng/không đọc được" (log + có tín hiệu cảnh báo), và lưu bản backup `.bak` trước khi ghi đè.

### [SettingsService.cs:25] — Deserialize case-sensitive mặc định — **nit**
- **Mô tả**: `JsonSerializer.Deserialize<AppSettings>(json)` dùng matching tên property phân biệt hoa thường; nếu `settings.json` được sửa tay với casing khác, các property bị bỏ qua im lặng → settings về mặc định mà không rõ lý do.
- **Gợi ý sửa**: Thêm `PropertyNameCaseInsensitive = true` vào `JsonSerializerOptions`, và cân nhắc báo lỗi khi có property không map được.

### [SettingsService.cs:33-38] — Không có khóa đồng bộ khi ghi đồng thời — **nit**
- **Mô tả**: Nếu hai thread gọi `Save` cùng lúc (vd tự động lưu nền + lưu khi đổi setting), có thể ghi đè/chồng chéo. Dự án có vẻ dùng luồng UI đơn, nên rủi ro thấp.
- **Gợi ý sửa**: Dùng `lock` hoặc gom các lần `Save` về một điểm duy nhất (dirty-flag + flush trên UI thread).

---

## 6. Kiểm tra rò rỉ process / file handle

- **`ElevatedAdminRunner.cs:45-58`** — `using var process = new Process { … }`: `Process` được dispose đúng (`using`), `WaitForExitAsync` đợi đủ rồi mới trả về, helper process được khởi chạy một lần cho một job và kết thúc. **Không phát hiện rò rỉ process handle trong đường chính.** Rủi ro còn lại chỉ là helper treo (không có timeout, xem mục 2.2) nhưng không phải rò rỉ handle vì `using` vẫn dispose sau khi `WaitForExitAsync` trả về.
- **`ElevatedAdminRunner.cs:24-32, 73`** — Xóa `result.json` cũ và đọc `result.json` qua `File.Delete` / `File.ReadAllTextAsync`: cả hai là API mở-đóng nội bộ, không giữ handle. **Không rò rỉ.**
- **`ReportExporter.cs:21, 45, 75`** và **`ScanLog.cs:23`** và **`SettingsService.cs:24, 37`** — `File.WriteAllText` / `File.ReadAllText` / `File.ReadAllTextAsync` đều tự mở-ghi-đóng. **Không giữ file handle.**
- **Kết luận**: không phát hiện rò rỉ process hoặc file handle trong toàn khu vực Services. Lỗi liên quan tài nguyên duy nhất đáng chú ý là thiếu timeout cho helper process (mục 2.2), gây treo chứ không gây rò rỉ.

---

## 7. Tổng hợp rủi ro quan trọng nhất (3-5)

1. **Root cứng `H:\HezbClean` + `EnsureCreated` không bọc ngoại lệ** ([AppPaths.cs:7], [AppPaths.cs:15-20], lan sang [ElevatedAdminRunner.cs:15-17], [ReportExporter.cs:81], [SettingsService.cs:35]): trên máy không có ổ `H:`, toàn bộ Services crash ngay khi chạy — đây là ứng dụng dọn dẹp ổ đĩa có thể chạy trên máy bất kỳ. **major**.
2. **`SettingsService.Save` không nguyên tử, không bắt ngoại lệ** ([SettingsService.cs:33-38]): mất cài đặt người dùng im lặng khi ghi hỏng, ngoại lệ IO không được xử lý ở caller. **major**.
3. **Catch-all nuốt `OperationCanceledException`** ([ElevatedAdminRunner.cs:77-80]): hủy bỏ bị báo thành lỗi thật "helper produced no result", hành vi hủy không nhất quán với dòng 58. **major**.
4. **Export báo cáo thiếu locale/CSV không thoát đúng** ([ReportExporter.cs:68-71], [ReportExporter.cs:85], [ReportExporter.cs:18]): báo cáo HTML hardcode tiếng Việt bất kể ngôn ngữ đang chọn; CSV có thể vỡ cột với dấu phẩy/xuống dòng trong `TitleKey`. **minor** nhưng ảnh hưởng trực tiếp đến sản phẩm xuất ra cho người dùng.
5. **Tên file log/báo cáo theo giây — ghi đè dữ liệu** ([ScanLog.cs:14], [ReportExporter.cs:82]): hai lần ghi trong cùng một giây làm mất log/báo cáo trước đó. **minor**.

Không phát hiện lỗi critical trong khu vực Services.