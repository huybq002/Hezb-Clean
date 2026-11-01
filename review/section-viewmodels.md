# Rà soát ViewModels

**Phạm vi**: 12 file trong `src/HezbClean.App/ViewModels/` — MainViewModel.cs, ScanViewModel.cs, DashboardViewModel.cs, DriveOptionViewModel.cs, QuickWinViewModel.cs, NavItemViewModel.cs, ResultsViewModel.cs (gồm CategoryRowViewModel, ResultItemRowViewModel), CategoryDetailViewModel.cs (gồm DetailItemViewModel), CleanupPlanViewModel.cs (gồm CleanupActionRowViewModel), ExecutionViewModel.cs (gồm ExecutionStepRowViewModel), ReportViewModel.cs (gồm ReportRowViewModel), SettingsViewModel.cs (gồm ScheduleOptionViewModel).

**Chế độ**: chỉ-đọc — không sửa bất kỳ file nào. Đối chiếu với `review/notes-support.md` (bảng property/command chuẩn). Mỗi lỗi đều dẫn số dòng thực tế trong code hiện tại.

---

## 1. MainViewModel.cs

### [MainViewModel.cs:129, 140] NavigateFresh("plan") / NavigateFresh("execution") ghi đè lựa chọn của người dùng — **major**
- **Mô tả**: Cả hai nhánh đều gọi `ResultsVM.SelectSafeCommand.Execute(null)` trước khi tạo kế hoạch. Nếu người dùng đã chọn tùy chỉnh trong màn hình Results (ví dụ chọn thêm category `Caution`/`Dangerous`), việc bấm nav "Plan" (hoặc "Execution") sẽ reset toàn bộ lựa chọn về chỉ các mục `Safe`, làm mất lựa chọn đã xây dựng mà không có xác nhận nào. Đây là mất dữ liệu lựa chọn — sai hành vi chính của luồng Results → Plan.
- **Gợi ý sửa**: Chỉ chạy SelectSafe khi chưa có lựa chọn nào:
  ```csharp
  case "plan":
      if (!ResultsVM.HasData) { ShowScreen("Results"); break; }
      if (ResultsVM.SelectedCount == 0) ResultsVM.SelectSafeCommand.Execute(null);
      PlanVM.Load(ResultsVM.GetSelectedCategories(), false);
      ShowScreen("Plan");
      break;
  ```
  Tương tự cho nhánh `"execution"`. Hoặc nếu mục đích là "quick safe plan", cần tách command riêng thay vì chiếm luôn hành vi nav.

### [MainViewModel.cs:429-432] Catch-all rỗng nuốt ngoại lệ của scheduled scan — **minor**
- **Mô tả**: `RunScheduledScanAsync` bọc toàn bộ `ScanAsync` trong `try { ... } catch { }` không ghi log, không cập nhật trạng thái, không thông báo cho người dùng. Scan định kỳ thất bại hoàn toàn im lặng (comment `must stay silent` là cố ý nhưng người dùng không hề biết bản quét bị hỏng; log lỗi cũng không có).
- **Gợi ý sửa**: Giữ im lặng với UI nhưng ghi log thất bại:
  ```csharp
  catch (Exception ex)
  {
      ScanLog.WriteError("Scheduled scan failed", ex); // hoặc tương đương
  }
  ```
  (chỉ khi `ScanLog` có kênh lỗi; tối thiểu ghi vào log file).

### [MainViewModel.cs:34] Parallelism chỉ được snapshot một lần lúc khởi tạo, đổi Settings không có hiệu lực — **minor**
- **Mô tả**: `_scanService = new NativeScanService(RuleCatalog.Default, settings.Parallelism)` được tạo một lần trong constructor. `OnSettingsSaved` rebuild toàn bộ ViewModel nhưng dùng lại `_scanService` field cũ → thay đổi `Parallelism` trong Settings không áp dụng cho lần scan tiếp theo cho đến khi restart ứng dụng.
- **Gợi ý sửa**: Tạo lại scan service trong `BuildViewModels()` (hoặc trong `OnSettingsSaved`): `_scanService = new NativeScanService(RuleCatalog.Default, settings.Parallelism);` trước khi tạo `ScanVM`.

### [MainViewModel.cs:112] NavigateFresh("details") lấy category đầu tiên tùy ý — **minor**
- **Mô tả**: `ResultsVM.Rows.FirstOrDefault(r => r.Safety != SafetyLevel.Keep)?.Category` — ngoài guard null (về Results nếu không tìm thấy), nó mở *category đầu tiên có Safety != Keep theo thứ tự hiển thị của bộ lọc hiện tại*, không liên quan đến category người dùng đang quan tâm/chọn. Nếu `Filter` đang là `Safe`/`Dangerous`/... thì `Rows` chỉ chứa một phần categories → có thể mở nhầm category hoặc quay về Results dù dữ liệu vẫn có.
- **Gợi ý sửa**: Lấy category từ lựa chọn/trạng thái hiện tại (ví dụ row đang selected hoặc expanded đầu tiên), hoặc lấy từ `_allRows` thay vì `Rows`:
  ```csharp
  var row = ResultsVM.Rows.FirstOrDefault(r => r.Safety != SafetyLevel.Keep && r.IsSelected)
            ?? ResultsVM.Rows.FirstOrDefault(r => r.Safety != SafetyLevel.Keep);
  ```

---

## 2. ScanViewModel.cs

### [ScanViewModel.cs:204-212] StartAsync chỉ bắt OperationCanceledException — **major**
- **Mô tả**: `try` chỉ có `catch (OperationCanceledException)`. Mọi exception khác từ `_scanService.ScanAsync` (IOException, UnauthorizedAccessException, ...) sẽ thoát khỏi `StartAsync` — hàm được gọi qua `StartCommand.Execute(null)` (AsyncRelayCommand fire-and-forget, từ `BeginScan`) → exception không được xử lý → nguy cơ crash/exception unhandled; đồng thời UI kẹt trạng thái sai: `IsComplete` giữ `false`, `PhaseText` vẫn "Preparing", `StatusText` vẫn "Scanning" dù `IsScanning` đã về `false` trong `finally`. `Completed` không bao giờ được gọi → toàn bộ luồng Results/Plan không chạy.
- **Gợi ý sửa**: Bắt exception tổng và cập nhật trạng thái lỗi:
  ```csharp
  catch (Exception ex)
  {
      PhaseText = LocalizationService.T("Scan.Error"); // cần key mới
      ScanLog.WriteError(ex);
      IsComplete = false;
  }
  ```
  (đồng thời đảm bảo `Completed` không bị bỏ qua — hoặc thêm event `Failed(Exception)` để MainViewModel xử lý).

### [ScanViewModel.cs:211] Completed?.Invoke nằm trong try — phần cùng vấn đề trên — **major**
- **Mô tả**: `Completed?.Invoke(result)` chạy bên trong khối `try` (trước `catch`). Nếu handler (MainViewModel `ScanVM.Completed += ...` — chạy `ResultsVM.Load`, `DashboardVM.UpdateFromScan`, `ShowScreen`) ném exception, nó không phải `OperationCanceledException` → thoát unhandled giống lỗi trên.
- **Gợi ý sửa**: Di chuyển `Completed?.Invoke(result)` ra sau `finally` (ngoài try), hoặc bọc invoke riêng trong try/catch.

### [ScanViewModel.cs:182] CancellationTokenSource cũ không Dispose — **nit**
- **Mô tả**: Mỗi lần scan tạo `_cts = new CancellationTokenSource()` mới; CTS đã hoàn thành/cancel không được `Dispose()`, để GC thu hồi thay vì giải phóng tài nguyên liên quan (timer callback đăng ký trong CTS) — rò rỉ nhỏ qua nhiều lần scan.
- **Gợi ý sửa**: Trong `finally` của `StartAsync`:
  ```csharp
  finally
  {
      _cts?.Dispose();
      _cts = null;
      ...
  }
  ```

---

## 3. DashboardViewModel.cs

Không phát hiện lỗi. (`_selectedDrive` luôn khác null vì `Drives[0]` tồn tại — `DriveOptionViewModel.Load()` đảm bảo ≥ 1 phần tử; `UpdateFromScan` được gọi từ UI thread qua handler `Completed` của ScanViewModel nên không có race; `UsedPercent` đã có guard chia 0 ở `DriveOptionViewModel.cs:21`.)

## 4. DriveOptionViewModel.cs

### [DriveOptionViewModel.cs:58] Fallback hardcode dung lượng ổ đĩa — **nit**
- **Mô tả**: Khi liệt kê ổ đĩa thất bại hoặc không có ổ Fixed, tạo ổ giả `"C:"` với `237 * 1024^3 / 116 * 1024^3` (237 GB / 116 GB) hardcode — magic number, không phản ánh máy thật; nếu máy không có C: (hiếm) hoặc dung lượng khác, hiển thị sai thông tin.
- **Gợi ý sửa**: Đặt hằng số có tên (`FallbackTotalBytes`, `FallbackFreeBytes`) kèm comment rõ là giá trị demo, hoặc lấy giá trị thật qua `DriveInfo("C:")` nếu có thể.

*(`UsedPercent` :21 đã có guard `TotalBytes <= 0` trước phép chia — không phát hiện lỗi tại đây.)*

## 5. QuickWinViewModel.cs

Không phát hiện lỗi. (Tất cả property get-only, badge hardcode nhất quán với CategoryRowViewModel/DetailItemViewModel.)

## 6. NavItemViewModel.cs

Không phát hiện lỗi. (`Title` get-only từ `LocalizationService.T($"Nav.{Key}")`; `Refresh()` chỉ notify — không lệch với notes-support.md.)

## 7. ResultsViewModel.cs

### [ResultsViewModel.cs:195] Hardcode đường dẫn relocate root mặc định `H:\HezbClean\moved` — **minor**
- **Mô tả**: `_relocateRoot = string.IsNullOrWhiteSpace(relocateRoot) ? @"H:\HezbClean\moved" : relocateRoot;` — hardcode ổ `H:` cụ thể. Nếu máy không có ổ H: (hoặc H: là ổ khác), `MoveDestination` mặc định trỏ vào đường dẫn không tồn tại/hợp lệ — các action move được tạo với destination sai khi người dùng không tự nhập đích (same tại `CategoryDetailViewModel.cs:86`).
- **Gợi ý sửa**: Mặc định về đường dẫn hợp lệ trên ổ hệ thống hoặc theo cấu hình app, ví dụ `Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "HezbClean", "moved")` hoặc dùng chính `AppPaths.Root`.

### [ResultsViewModel.cs:514] So sánh enum bằng ToString() — **nit**
- **Mô tả**: `row.Safety.ToString() != Filter.ToString()` — khớp hai enum khác kiểu (`SafetyLevel` vs `ResultsFilter`) bằng tên chuỗi. Nếu `SafetyLevel` có thêm giá trị ngoài tập {Safe, Caution, Dangerous, Keep} (ví dụ `Unknown`/`Mixed`), các row đó không bao giờ xuất hiện ở bất kỳ filter nào khác `All` và vẫn có thể xuất hiện ở filter sai nếu trùng tên. Cách so sánh mong manh, khó bảo trì.
- **Gợi ý sửa**: Ánh xạ tường minh, ví dụ:
  ```csharp
  bool MatchesFilter(ScanCategory c) => Filter switch
  {
      ResultsFilter.All => true,
      ResultsFilter.Safe => c.Safety == SafetyLevel.Safe,
      ResultsFilter.Caution => c.Safety == SafetyLevel.Caution,
      ResultsFilter.Dangerous => c.Safety == SafetyLevel.Dangerous,
      ResultsFilter.Keep => c.Safety == SafetyLevel.Keep,
      _ => true
  };
  ```

### [ResultsViewModel.cs:361-366] Load gọi ApplyFilter nhiều lần thừa — **nit**
- **Mô tả**: `Filter = ResultsFilter.All` (setter → ApplyFilter), `SearchText = string.Empty` (setter → ApplyFilter), rồi `ApplyFilter()` gọi trực tiếp lần ba — cùng với `UpdateSelection()` cuối. Khi danh sách lớn, lọc lại 3 lần thừa; không sai kết quả nhưng lãng phí.
- **Gợi ý sửa**: Set backing field trực tiếp (`_filter = ResultsFilter.All; _searchText = string.Empty;`) rồi gọi `ApplyFilter()` một lần.

*(Đối chiếu: notes-support.md:317 ghi "HasDriveFolders không có OnPropertyChanged khi data thay đổi" — nhưng code hiện tại `Load` có `OnPropertyChanged(nameof(HasDriveFolders))` tại :369. Notes lỗi thời theo hướng tốt: code đã notify. Không phải lỗi binding.)*

## 8. CategoryDetailViewModel.cs

### [CategoryDetailViewModel.cs:86] Hardcode relocate root mặc định `H:\HezbClean\moved` — **minor**
- **Mô tả**: Giống `ResultsViewModel.cs:195` — cùng hằng số hardcode ổ `H:`. Ngoài ra nó được dùng trực tiếp trong quyết định `canMove` (:165 `!item.Path.StartsWith(_relocateRoot, ...)`) — nếu `_relocateRoot` sai, item vốn nằm trong thư mục đích lại được phép "move" vào chính nó.
- **Gợi ý sửa**: Dùng chung một nguồn cấu hình cho default relocate root (xem gợi ý ở ResultsViewModel.cs:195) — lý tưởng là hằng số/shared helper dùng chung cho cả hai VM.

## 9. CleanupPlanViewModel.cs

Không phát hiện lỗi. (`IsConfirmed` được notify đúng qua setter `ConfirmationText` và `Refresh`; `ApplyCommand` CanExecute dựa trên `IsConfirmed` — nhất quán; không có race vì toàn bộ thao tác trên UI thread.)

## 10. ExecutionViewModel.cs

### [ExecutionViewModel.cs:195, 233-239] Fire-and-forget `_ = RunAsync(...)` không bắt exception tổng — **major**
- **Mô tả**: `RunAsync` chỉ có `catch (OperationCanceledException)`; mọi exception khác từ `_executor.ExecuteAsync` (IOException khi xóa file, UnauthorizedAccessException, ...) làm Task fault nhưng không ai await → exception unobserved (nguy cơ crash/event unhandled tùy runtime), `_report` giữ `null`; `finally` vẫn set `IsRunning=false, IsFinished=true` → UI hiển thị "hoàn tất" trong khi thực tế thất bại, `ViewReportCommand` vô hiệu vì `_report == null`. Người dùng không thấy bất kỳ thông báo lỗi nào.
- **Gợi ý sửa**: Bắt exception tổng và đánh dấu thất bại rõ ràng:
  ```csharp
  catch (Exception ex)
  {
      AppendLog(LocalizationService.T("Exec.Failed") + " " + ex.Message);
      foreach (var step in Steps.Where(s => s.Status is StepStatus.Pending or StepStatus.Running))
          step.Status = StepStatus.Failed;
      IsFinished = true;
      // _report giữ null để ViewReport bị disable — đúng ý, nhưng cần thông báo lỗi cho UI
  }
  ```

### [ExecutionViewModel.cs:176-196] Start không guard IsRunning — **minor**
- **Mô tả**: `Start` không kiểm tra `IsRunning` và không `Cancel()` CTS cũ trước khi tạo `_cts = new CancellationTokenSource()` (:194) → nếu `Start` được gọi lần hai khi execution trước vẫn đang chạy (ví dụ luồng Apply → Execution rồi quay lại Plan và Apply lần nữa trong khi lần đầu chưa xong), hai `RunAsync` chạ