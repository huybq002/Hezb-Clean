# Rà soát UI — XAML bindings, converters, resources

**Phạm vi**: `src/HezbClean.App/Views/*.xaml` (+ code-behind), `MainWindow.xaml`, `App.xaml`, `Themes/Colors.xaml`, `Themes/Styles.xaml`.
**Chế độ**: chỉ-đọc — không sửa file nào.
**Trạng thái baseline**: build 0 warning / 0 error; test 14/14 pass.

---

## 1. ResultsView.xaml

### [ResultsView.xaml:212-217] TextBlock `MoveDestinationInvalid` chồng lấn lên editor Move Destination — **major**
- **Mô tả**: TextBlock cảnh báo `Results.MoveDestinationInvalid` được đặt **cùng `Grid.Row="0"`** với Grid chứa editor Move Destination (dòng 195-210). Cả hai đều ở `Grid.Row="0"` → chúng xếp chồng lên nhau trong cùng một ô. Khi `MoveDestinationValid == false`, dòng chữ đỏ "The move destination is invalid." sẽ hiển thị **đè lên** ô TextBox + nút Browse (cả ba nằm chung vùng), gây vỡ layout/hiển thị lỗi khó đọc. Về mặt logic `MoveDestinationValid` trả `false` khi nhập đường dẫn không hợp lệ (vd `Path.GetFullPath` ném), nên cảnh báo này có thể xuất hiện trong thực tế.
- **Gợi ý sửa**: Chuyển TextBlock cảnh báo sang `Grid.Row="1"` (hàng riêng bên dưới editor), hoặc đặt nó trong một StackPanel riêng bên dưới; không dùng chung ô lưới với control nhập.

### [ResultsView.xaml:143] Expander không kiểm soát chiều cao / virtualize — **minor**
- **Mô tả**: `Expander IsExpanded="{Binding IsExpanded, Mode=TwoWay}"` bọc `ItemsControl ItemsSource="{Binding Items}"` nằm ngay trong DataTemplate của từng row trong `ItemsControl` (không virtualize). Với hàng nghìn items trong một category (vd browser cache), mỗi lần expand đều dựng toàn bộ các hàng con — không virtual hóa, có thể gây giật/trễ khi mở nhiều category lớn. Đây là vấn đề hiệu năng hơn là lỗi đúng/sai.
- **Gợi ý sửa**: Cân nhắc `VirtualizingStackPanel` cho ItemsControl con, hoặc giới hạn hiển thị (vd hiện top N kèm "show more").

## 2. DashboardView.xaml

### [DashboardView.xaml:15-16, 19-20, 29-30, 38, 41, 43] Hardcode màu `#CCFFFFFF`, `#B3FFFFFF`, `#33FFFFFF` trong hero — **nit**
- **Mô tả**: Hero gradient dùng màu trắng pha alpha hardcode trực tiếp trong XAML thay vì resource key từ Colors.xaml. Không sai hành vi, nhưng phá vỡ chủ đề tập trung (theme tokens) và khó tùy biến khi đổi theme.
- **Gợi ý sửa**: Thêm key như `HeroTextSecondary` / `HeroTrackBrush` vào Colors.xaml và dùng `{StaticResource}`.

### [DashboardView.xaml:21-24] ComboBox chọn ổ đĩa không xử lý khi Drives rỗng — **nit**
- **Mô tả**: `ItemsSource="{Binding Drives}"` + `SelectedItem="{Binding SelectedDrive, Mode=TwoWay}"`. DriveOptionViewModel.Load() đảm bảo ≥ 1 phần tử (fallback ổ giả), nên hiện tại an toàn — nhưng nếu fallback bị bỏ sau này, `SelectedDrive` có thể null và ComboBox hiển thị trống. Không phải lỗi hiện tại.

## 3. ScanView.xaml

Không phát hiện lỗi. (`IsScanning` điều khiển đúng visibility của Start/Cancel; `Progress`/`PercentText` đã có guard trong ViewModel.)

## 4. CategoryDetailView.xaml

Không phát hiện lỗi binding. (`Category.Id`/`CategoryName`/`Items`/`SelectedSummary`/`CanMove` đều khớp ViewModel; `StatusMessage` dùng `NonEmptyToVisibility` đúng.)

## 5. CleanupPlanView.xaml

### [CleanupPlanView.xaml:52] CheckBox `IsSelected` không `IsEnabled` — **nit**
- **Mô tả**: CheckBox chọn action (`IsChecked="{Binding IsSelected, Mode=TwoWay}"`) không có ràng buộc `IsEnabled` như ResultsView (dòng 83-84 dùng `IsEnabled="{Binding CanSelect}"`). Nếu một action không nên bỏ chọn (vd safety Keep), người dùng vẫn có thể tắt nó. Hiện tại CleanupActionRowViewModel không có `CanSelect` nên hành vi mặc định là mọi action đều chọn/bỏ chọn được — nhất quán với thiết kế (kế hoạch do người dùng xây), nhưng nếu sau này có action bắt buộc sẽ cần guard.

## 6. ExecutionView.xaml

### [ExecutionView.xaml:85-88] TextBlock `StatusText` bind `Foreground` bằng converter StepStatusToBrush nhưng không có parameter — **minor**
- **Mô tả**: `Foreground="{Binding Status, Converter={StaticResource StepStatusToBrush}}"` — converter này trả brush theo StepStatus mà không cần parameter, đúng. Tuy nhiên `StepStatusToBrushConverter` trả `TextMutedBrush` cho Pending và `AccentBrush` cho Running — nếu theme không có `AccentBrush` (Colors.xaml có `AccentBrush` — đã kiểm tra), fallback `Brushes.Transparent` làm chữ biến mất. Hiện tại `AccentBrush` tồn tại trong Colors.xaml nên không phải lỗi thực tế, chỉ ghi chú phụ thuộc resource.
- **Kết luận**: Không phải lỗi hiện tại (key tồn tại), chỉ nêu để tránh hồi quy khi đổi theme.

## 7. ReportView.xaml

### [ReportView.xaml:104-107] `Message` luôn `Foreground=RedBrush` kể cả khi là thông báo thành công — **nit**
- **Mô tả**: TextBlock `Message` của từng row report gắn cứng `Foreground="{StaticResource RedBrush}"` và chỉ hiển thị khi `Message` không rỗng (`NonEmptyToVisibility`). Nếu một row thành công có kèm message (vd "Moved to X"), nó sẽ hiện màu đỏ gây hiểu nhầm là lỗi. Hiện tại `ReportRowViewModel.Message` chủ yếu mang nội dung lỗi, nên hành vi đúng phần lớn thời gian.
- **Gợi ý sửa**: Bind màu theo `Status` (dùng `StepStatusToBrush`) thay vì hardcode RedBrush.

## 8. SettingsView.xaml

### [SettingsView.xaml:49-50] Slider Parallelism không hiển thị giá trị hiện tại bên cạnh — **nit**
- **Mô tả**: Slider `Value="{Binding Parallelism}"` và TextBlock `ParallelismText` hiển thị riêng (ở grid phía trên). Hai control không liên kết trực quan: người dùng kéo slider nhưng không thấy giá trị thay đổi ngay cạnh thanh trượt. Không sai binding (`ParallelismText` được notify qua `OnPropertyChanged(nameof(ParallelismText))` trong setter), chỉ là UX.

*(Đã đối chiếu: `AdminDismAnalyzeTimeoutMinutes`, `AdminDismCleanupTimeoutMinutes`, `AdminDiskCleanupTimeoutMinutes`, `ScheduledScanHours` với `SelectedValuePath="Hours"` trên `ScheduleOptionViewModel(int Hours, string Label)` — tất cả khớp.)*

## 9. MainWindow.xaml

Không phát hiện lỗi binding. (`NavItems`/`SelectedNav`/`IsDemo`/`CurrentViewModel.Title|Subtitle`/`ScanNowCommand`/`SetLanguageCommand` đều khớp MainViewModel; `BoolToVis` cho `IsDemo` đúng chiều.)

## 10. App.xaml

Không phát hiện lỗi. (9 converter được khai báo đầy đủ; 8 DataTemplate ánh xạ đúng DataType ↔ View; `Strings.vi.xaml` là default — khớp `LocalizationService.CurrentLanguage = "vi-VN"`.)

## 11. Kiểm tra tổng thể binding (đối chiếu notes-support.md)

- Mọi `{Binding}` trong các view đã đối chiếu với bảng property/command trong `review/notes-support.md` + mã ViewModel thực tế — **không có binding trỏ tới property không tồn tại**.
- Mọi `{StaticResource}` dùng trong Views/MainWindow/App đã kiểm tra tồn tại trong `Themes/Colors.xaml`, `Themes/Styles.xaml`, `App.xaml` — **không có key thiếu** (45 key StaticResource đều defined).
- Mọi `{DynamicResource}` (chuỗi ngôn ngữ) đều có key trong `Strings.en.xaml`/`Strings.vi.xaml` (250 key, khớp 100%).
- Code-behind: tất cả 8 view `.xaml.cs` đều chỉ `InitializeComponent()` — không có logic, không có lỗi.

---

## Tổng quan

| Mức độ | Số lượng | Mô tả |
|---|---|---|
| critical | 0 | — |
| major | 1 | ResultsView MoveDestinationInvalid chồng lấn editor |
| minor | 2 | Expander không virtualize; ExecutionView StatusText phụ thuộc AccentBrush |
| nit | 4 | Hero hardcode alpha; ComboBox rỗng tiềm năng; Plan checkbox không IsEnabled; Report Message luôn đỏ |

Lớp UI nhìn chung sạch: không có binding lỗi, không có resource thiếu, không có lỗi runtime trong code-behind. Lỗi major duy nhất là layout chồng lấn trong ResultsView (cần sửa). Các nit mang tính cải thiện UX/theme.
