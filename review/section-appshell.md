# Báo cáo rà soát khu vực App shell — src/HezbClean.App/App.xaml.cs + MainWindow.xaml.cs

Phạm vi rà soát (chỉ-đọc):
- `src/HezbClean.App/App.xaml.cs`
- `src/HezbClean.App/MainWindow.xaml.cs`

## 1. src/HezbClean.App/App.xaml.cs

### [App.xaml.cs:14] Không đặt `args.Handled = true` trong handler `DispatcherUnhandledException` — **major**

Handler `DispatcherUnhandledException` chỉ ghi log nhưng không gán `args.Handled = true`. Do đó dù exception đã được bắt để log, WPF vẫn coi nó là chưa xử lý và ứng dụng sẽ bị đóng (kèm crash dialog). Với một ứng dụng dọn dẹp đang chạy tác vụ dài, một exception rời rạc (ví dụ trong một command không bắt exception) sẽ giết toàn bộ ứng dụng dù đã được "xử lý" trong handler này.

Gợi ý sửa: đặt `args.Handled = true` sau khi log (có thể kèm thông báo cho người dùng tùy chính sách sản phẩm), để ứng dụng tiếp tục chạy sau khi log xong:

```csharp
DispatcherUnhandledException += (_, args) =>
{
    LogError(args.Exception);
    args.Handled = true;
};
```

Lưu ý: `AppDomain.CurrentDomain.UnhandledException` (dòng 15) không thể ngăn quá trình kết thúc — ở đó chỉ log là đúng giới hạn khả thi. Nhưng chính vì vậy, không đặt `Handled = true` ở dòng 14 đồng nghĩa với việc *mọi* exception chưa bắt đều kết thúc ứng dụng, chỉ sau khi ghi 1 dòng log.

### [App.xaml.cs:48-59] Xử lý `--drive=` và `--scan` sau `window.Show()` — **minor**

`--screen=` được xử lý **trước** `window.Show()` (dòng 37-44), nhưng `--drive=` (dòng 48-54) và `--scan` (dòng 56-59) lại được xử lý **sau** khi cửa sổ đã hiển thị. Nếu `SetScanDrive(...)` hoặc `StartScanNow(...)` gây điều hướng màn hình hoặc cập nhật UI (rất có khả năng vì `--scan` khởi động một lần quét ngay), cửa sổ sẽ hiển thị trạng thái ban đầu rồi mới nhảy sang màn hình/tác vụ mục tiêu — gây hiệu ứng chớp (flicker) và làm công việc bắt đầu trễ.

Gợi ý sửa: gom toàn bộ xử lý tham số dòng lệnh vào trước `window.Show()`, hoặc ít nhất gọi `window.Show()` sau khi đã áp dụng cả `--drive=`/`--scan`. Nếu cần cửa sổ hiển thị trước khi quét, hãy khởi động quét không đồng bộ (fire-and-forget có bắt exception) trước khi Show.

### [App.xaml.cs:62-80] `LogError` ghi file không đồng bộ hóa — **minor**

`LogError` được gọi từ ít nhất hai luồng khác nhau: UI thread (qua `DispatcherUnhandledException`) và thread bất kỳ (qua `AppDomain.UnhandledException`). `File.AppendAllText` mở file mỗi lần ghi; hai lần ghi đồng thời có thể gây `IOException` (file đang bị chiếm dụng) — lỗi này bị nuốt bởi `catch {}` (dòng 76-79), nên log có thể bị mất lặng lẽ hoặc ghi lẫn lộn giữa hai luồng. Với file `errors.log` dùng để chẩn đoán lỗi sản phẩm thì việc mất log là điều đáng tiếc ngay ở nơi duy nhất có thể ghi nhận sự cố.

Gợi ý sửa: tuần tự hóa việc ghi bằng một lock tĩnh (ví dụ `private static readonly object LogLock = new();` bao quanh `File.AppendAllText`), hoặc dùng một logger có hàng đợi; cân nhắc `FileShare.ReadWrite` khi mở file nếu muốn giữ append không đồng bộ.

### [App.xaml.cs:39-41] Không kiểm tra giá trị rỗng của `--screen=` — **nit**

Nếu tham số đúng bằng chuỗi `"--screen="` (không có giá trị), slice `argument["--screen=".Length..]` trả về chuỗi rỗng và truyền thẳng `NavigateFresh("")` vào ViewModel — không có guard nào ở tầng App shell. Hành vi phụ thuộc vào việc ViewModel có tự kiểm tra chuỗi rỗng hay không.

Gợi ý sửa: kiểm tra `value.Length > 0` trước khi gọi `NavigateFresh`, và bỏ qua tham số rỗng. Tương tự cho `--drive=` (dòng 48-54) nếu `SetScanDrive` không tự xử lý chuỗi rỗng.

### [App.xaml.cs:34] `BitmapImage` tạo với kiểu nạp deferred, không `Freeze()` — **nit**

`new BitmapImage(new Uri(iconFile, ...))` dùng `CacheOption` mặc định (deferred/on-demand): dữ liệu ảnh chỉ được đọc khi render, và `BitmapImage` này không được `Freeze()`. Nếu file `hezb.ico` bị thay thế/khóa sau khi chương trình khởi động (một ứng dụng dọn dẹp có thể tác động đến file trên ổ), việc nạp trễ có thể fail tại thời điểm render thay vì lúc khởi động. Không phải lỗi thread-safety vì được tạo trên UI thread.

Gợi ý sửa: dùng `BitmapCacheOption.OnLoad` và gọi `Freeze()` trước khi gán cho `window.Icon`, hoặc bọc trong try/catch để fallback về icon mặc định nếu ảnh hỏng.

## 2. src/HezbClean.App/MainWindow.xaml.cs

**không phát hiện vấn đề** — file 12 dòng chỉ khởi tạo component, không có logic, binding, thread, tài nguyên hay nullable warning nào đáng chú ý.

## 3. Các rủi ro quan trọng nhất

1. **Mọi exception chưa bắt đều giết ứng dụng** — `DispatcherUnhandledException` chỉ log mà không đặt `Handled = true` (App.xaml.cs:14), nên các lỗi `async void` không bắt exception (thường thấy ở command/viewmodel) sẽ đóng ứng dụng ngay giữa tác vụ dọn dẹp.
2. **Xử lý tham số dòng lệnh tách làm hai giai đoạn quanh `window.Show()`** (App.xaml.cs:37-59) — `--drive=`/`--scan` chạy sau khi cửa sổ hiển thị, gây chớp màn hình và khởi động tác vụ trễ.
3. **Ghi log không an toàn luồng** (App.xaml.cs:62-80) — hai luồng ghi `errors.log` đồng thời có thể ném IOException bị nuốt im lặng, làm mất chính log chẩn đoán sự cố.
4. **Thiếu guard cho tham số dòng lệnh rỗng** (`--screen=`, `--drive=`) — hành vi phụ thuộc vào ViewModel, dễ sinh lỗi khi người dùng truyền tham số trống.
