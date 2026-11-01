# Rà soát Infrastructure & Localization

**Phạm vi**: `src/HezbClean.App/Infrastructure/` (ObservableObject.cs, RelayCommand.cs, Converters.cs, CategoryBadgeConverter.cs, Formatting.cs, LocalizationService.cs) + `src/HezbClean.App/Resources/Strings.en.xaml`, `Strings.vi.xaml`.
**Chế độ**: chỉ-đọc — không sửa file nào.

---

## 1. Infrastructure

### [RelayCommand.cs:48-66] `AsyncRelayCommand.Execute` là `async void` không bắt exception — **major**
- **Mô tả**: `Execute` được khai báo `async void` — mọi exception ném ra từ `_execute()` (vd `ScanViewModel.StartAsync` chạy qua `AsyncRelayCommand` ở `ScanViewModel.cs:33`) sẽ lan lên **synchronization context của UI thread** dưới dạng unhandled exception. Kết hợp với `ScanViewModel.StartAsync` chỉ bắt `OperationCanceledException` (đã ghi ở section-viewmodels.md), một `IOException`/`UnauthorizedAccessException` từ scan sẽ crash ứng dụng hoặc kích hoạt `DispatcherUnhandledException` (mà `App.xaml.cs:14` **không đặt `args.Handled = true`** — xem section-appshell.md). Riêng `finally` có quét `_isRunning = false`, nhưng exception vẫn nuốt mất thông báo lỗi chi tiết cho ViewModel/UI.
- **Gợi ý sửa**: Bắt exception trong `AsyncRelayCommand`:
  ```csharp
  try { await _execute(); }
  catch (Exception ex) { /* route to a global handler / log / rethrow on dispatcher */ }
  finally { ... }
  ```
  Hoặc đảm bảo mọi `Func<Task>` truyền vào đều tự bắt exception nội bộ (như phần lớn VM hiện làm). Tối thiểu nên ghi log.

### [RelayCommand.cs:48] `async void Execute` không param `object?` — **nit**
- **Mô tả**: `_execute` là `Func<Task>` không nhận `ICommand` parameter — nhất quán với các ViewModel chỉ `Execute(null)`. Không phải lỗi.

### [Converters.cs:50] `EnumToBoolConverter.Convert` so sánh `ToString()` — **nit (cùng gốc với ResultsViewModel.cs:514)**
- **Mô tả**: So khớp enum bằng `value?.ToString()` vs `parameter?.ToString()` (case-insensitive). Nếu một enum value có tên lặp với enum khác (vd `SafetyLevel.Caution` vs `ResultsFilter.Caution` trong cùng một `EnumToBool` binding), có thể khớp nhầm. Hiện tại enum `EnumToBool` chỉ dùng cho `ResultsFilter` (ResultsView) và `StepStatus` (khi cần), không trùng tên — an toàn trong phạm vi hiện tại.
- **Gợi ý sửa**: `ConvertBack` dùng `Enum.Parse` đúng chuẩn (dòng 55-61) — tốt; chỉ khuyến nghị `Convert` cũng parse theo `targetType` nếu mở rộng sau này.

### [Converters.cs:39, 102] `TryFindResource(key) as Brush ?? Brushes.Transparent` — fallback Transparent — **minor**
- **Mô tả**: `SafetyToBrushConverter` và `StepStatusToBrushConverter` fallback về `Brushes.Transparent` khi key không tìm thấy. Nếu theme thiếu một key brush (vd đổi Colors.xaml), control sẽ hiển thị **trong suốt** (mất màu) thay vì màu trung tính nhìn thấy được — lỗi khó phát hiện. Hiện tại tất cả key `GreenSoftBrush`/`AmberSoftBrush`/... đều tồn tại trong Colors.xaml (đã kiểm tra), nên không phải lỗi thực tế.
- **Gợi ý sửa**: Fallback về màu trung tính mặc định (vd `SystemColors` hoặc `TextSecondaryBrush`) kèm Debug assert khi key thiếu.

### [LocalizationService.cs:7] `CurrentLanguage` không thread-safe, đọc/ghi từ nhiều luồng — **minor**
- **Mô tả**: `CurrentLanguage { get; private set; }` và `LanguageChanged` event — không có lock. `SetLanguage` chạy trên UI thread (qua command), `T()` thường chạy trên UI thread nhưng một số callback của `LanguageChanged` có thể chạy trên thread khác (nếu subscriber đăng ký từ worker). Giá trị string trong .NET không bị torn read, nên rủi ro thấp; chỉ là ghi chú consistency nếu sau này mở rộng đa luồng.

### [LocalizationService.cs:18] `languageCode.StartsWith("en")` → chuỗi khác (vd "entropy") thành en-US — **nit**
- **Mô tả**: Bất kỳ chuỗi nào bắt đầu bằng "en" (không phân biệt hoa thường) đều chuyển sang en-US; mọi thứ khác (kể cả "fr", "zh-CN") về vi-VN. Đối với app 2 ngôn ngữ thì chấp nhận được, nhưng nếu UI/CLI truyền language không hợp lệ sẽ im lặng thành vi thay vì báo lỗi.
- **Gợi ý sửa**: Chỉ chấp nhận "en-US"/"vi-VN" tường minh, còn lại fallback có log.

### [Formatting.cs:7-23] `Formatting.Size` cho bytes âm — **nit**
- **Mô tả**: `Size(long bytes)` không kiểm tra bytes < 0. Nếu một category có `SizeBytes` âm (bug dữ liệu), sẽ hiển thị "-1 KB" vô nghĩa. Không xảy ra trong luồng bình thường (SizeBytes luôn ≥ 0 từ scanner).
- **Gợi ý sửa**: `if (bytes < 0) return "—";` hoặc `Math.Max(0, bytes)`.

### [ObservableObject.cs] — không phát hiện lỗi
- `SetProperty` dùng `EqualityComparer<T>.Default` — đúng chuẩn; `OnPropertyChanged` luôn invoke trên luồng gọi — vì các ViewModel cập nhật property từ UI thread (scan/execution marshal về UI qua Dispatcher) nên không có race. Các VM cập nhật từ background (nếu có trong tương lai) cần Dispatcher.Invoke — hiện không có.

---

## 2. Localization — đối chiếu en/vi

| Kiểm tra | Kết quả |
|---|---|
| Tổng key `Strings.en.xaml` | **250** |
| Tổng key `Strings.vi.xaml` | **250** |
| Key chỉ có ở en (thiếu bản dịch vi) | **0** |
| Key chỉ có ở vi (thừa) | **0** |
| Key lệch placeholder `{0}`/`{1}` (cùng key, số placeholder khác nhau giữa en/vi) | **0** |
| Key `{DynamicResource}` dùng trong XAML-MainWindow/Views không tồn tại trong resource | **0** |

→ **Localization en/vi khớp 100%**: cùng 250 key, không key-số lệch, không placeholder lệch. Không phát hiện lỗi localization.

### Ghi chú quan sát (không phải lỗi)
- `App.xaml:12` nạp `Strings.vi.xaml` làm default — khớp `LocalizationService.CurrentLanguage = "vi-VN"`.
- `MainWindow.xaml:72-75` hai nút VI/EN gọi `SetLanguageCommand` với `CommandParameter="vi-VN"`/`"en-US"`; `LocalizationService.SetLanguage` đúng cách đổi `MergedDictionaries` tại chỗ (không nạp chồng).
- Grep `{DynamicResource <key>}` trong MainWindow.xaml + Views đối chiếu với 250 key → tất cả đều tồn tại.

---

## Tổng quan

| Mức độ | Số lượng | Mô tả |
|---|---|---|
| critical | 0 | — |
| major | 1 | `AsyncRelayCommand` async void không bắt exception (kết hợp nguy cơ crash) |
| minor | 2 | fallback Transparent khi thiếu brush; `CurrentLanguage` không thread-safe |
| nit | 3 | `EnumToBool` so bằng ToString; SetLanguage prefix "en"; Formatting.Size bytes âm |

Localization hoàn toàn khớp. Điểm Infrastructure đáng chú ý nhất là `AsyncRelayCommand` không bắt exception — nó khuếch đại các lỗi "bắt thiếu" đã thấy ở ScanViewModel/ExecutionViewModel thành crash tiềm ẩn.