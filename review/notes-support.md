# Ghi chú hỗ trợ — DataContext & ViewModel (đối chiếu binding)

File này là tài liệu trung gian do nhóm phân tích tạo ra, phục vụ đối chiếu binding của các view. Không phải và không thay thế `review/section-ui.md`.

## 1. DataContext của từng view

- Toàn bộ view thừa hưởng DataContext từ `MainWindow` (set tại `App.xaml.cs:29`): `new MainWindow { DataContext = viewModel }` với `viewModel` là `MainViewModel`.
- `MainWindow.xaml.cs` không set DataContext (chỉ `InitializeComponent()`).
- `MainViewModel.CurrentViewModel` (kiểu `object`, `MainViewModel.cs:59-63`) là property chứa ViewModel của màn hình hiện tại; các view con được render qua mechanism này và bind vào chính ViewModel con đó (thường qua DataTemplate/ContentControl). Không view nào set `DataContext` riêng trong code-behind (xác nhận bằng grep toàn bộ `*.xaml.cs`: chỉ `App.xaml.cs:29` có DataContext).
- Bản đồ key → ViewModel (`MainViewModel.ShowScreen`, `MainViewModel.cs:285-295`):
  - `Scan` → `ScanViewModel`
  - `Results` → `ResultsViewModel`
  - `Plan` → `CleanupPlanViewModel`
  - `Report` → `ReportViewModel`
  - `Settings` → `SettingsViewModel`
  - `Details` → `CategoryDetailViewModel`
  - `Execution` → `ExecutionViewModel`
  - mặc định (`Dashboard`) → `DashboardViewModel`

## 2. Bảng property/command chính xác từng ViewModel

Định dạng: `Tên property — kiểu — file:dòng`.

### MainViewModel (`ViewModels/MainViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `NavItems` | `ObservableCollection<NavItemViewModel>` | :57 |
| `CurrentViewModel` | `object` | :59-63 |
| `IsDemo` | `bool` (setter private) | :65-69 |
| `SelectedNav` | `NavItemViewModel?` (two-way) | :71-81 |
| `ScanNowCommand` | `ICommand` | :83 (khởi tạo :49) |
| `SetLanguageCommand` | `ICommand` | :84 (khởi tạo :50) |
| Phương thức public: `NavigateFresh(string)` :95, `SetScanDrive(string)` :311, `StartScanNow(bool)` :328 | | |

### ScanViewModel (`ViewModels/ScanViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :48-49 |
| `IsScanning` | `bool` (setter private) | :51-64 |
| `IsComplete` | `bool` (setter private) | :66-76 |
| `IsIdle` | `bool` (get-only) | :78 |
| `FullScan` | `bool` (two-way) | :80-84 |
| `Progress` | `double` (setter private) | :86-90 |
| `PhaseText` | `string` (setter private) | :92-96 |
| `CurrentPath` | `string` (setter private) | :98-102 |
| `FilesText` | `string` (setter private) | :104-108 |
| `BytesText` | `string` (setter private) | :110-114 |
| `ElapsedText` | `string` (setter private) | :116-120 |
| `PercentText` | `string` (setter private) | :122-126 |
| `DriveLabel` | `string` (setter private) | :128-132 |
| `StatusText` | `string` (get-only) | :134-138 |
| `StartCommand` | `ICommand` | :140 (AsyncRelayCommand, khởi tạo :33) |
| `CancelCommand` | `ICommand` | :141 (RelayCommand, khởi tạo :34) |

### DashboardViewModel (`ViewModels/DashboardViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :38-39 |
| `Drives` | `ObservableCollection<DriveOptionViewModel>` | :41 |
| `QuickWins` | `ObservableCollection<QuickWinViewModel>` | :42 |
| `SelectedDrive` | `DriveOptionViewModel` (two-way) | :44-59 |
| `DriveLabel` | `string` (get-only) | :61 |
| `FreeText`, `TotalText`, `UsedText` | `string` (get-only) | :62-64 |
| `UsedPercent` | `double` (get-only) | :65 |
| `UsedPercentText` | `string` (get-only) | :66 |
| `RecoverableText` | `string` (get-only) | :67 |
| `LastScanText` | `string` (get-only) | :68 |
| `ScanNowCommand` | `ICommand` | :90 (khởi tạo :23) |
| `ViewAllCommand` | `ICommand` | :91 (khởi tạo :24) |
| `OpenCategoryCommand` | `ICommand` (parameter = `QuickWinViewModel`) | :92 (khởi tạo :25-31) |

### DriveOptionViewModel (`ViewModels/DriveOptionViewModel.cs`)
| Property | Kiểu | Nguồn |
|---|---|---|
| `Name` | `string` (get-only) | :16 |
| `Label` | `string` (get-only) | :17 |
| `TotalBytes` | `long` (get-only) | :18 |
| `FreeBytes` | `long` (get-only) | :19 |
| `UsedBytes` | `long` (get-only) | :20 |
| `UsedPercent` | `double` (get-only) | :21 |
| `FreeText`, `TotalText` | `string` (get-only) | :22-23 |

### QuickWinViewModel (`ViewModels/QuickWinViewModel.cs`)
| Property | Kiểu | Nguồn |
|---|---|---|
| `Id` | `string` (get-only) | :36 |
| `Name` | `string` (get-only) | :37 |
| `Description` | `string` (get-only) | :38 |
| `SizeText` | `string` (get-only) | :39 |
| `Safety` | `SafetyLevel` (get-only) | :40 |
| `SafetyText` | `string` (get-only) | :41 |
| `BadgeText` | `string` (get-only) | :42 |

### ResultsViewModel (`ViewModels/ResultsViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :206-207 |
| `Rows` | `ObservableCollection<CategoryRowViewModel>` | :209 |
| `Filter` | `ResultsFilter` (enum: All/Safe/Caution/Dangerous/Keep, :172-179; two-way) | :211-221 |
| `SearchText` | `string` (two-way) | :223-233 |
| `LastScanText` | `string` (setter private) | :235-239 |
| `TotalText` | `string` (setter private) | :241-245 |
| `FilesText` | `string` (setter private) | :247-251 |
| `SelectedCount` | `int` (get-only) | :253 |
| `SelectedBytes` | `long` (get-only) | :254 |
| `SelectedSummary` | `string` (get-only) | :255-258 |
| `HasSelection` | `bool` (get-only) | :259 |
| `IsPreview` | `bool` (get-only) | :260 |
| `HasData` | `bool` (get-only) | :261 |
| `EmptyStateText` | `string` (get-only) | :262 |
| `MoveDestination` | `string` (two-way) | :264-275 |
| `HasDriveFolders` | `bool` (get-only) | :277 |
| `MoveDestinationValid` | `bool` (get-only) | :279-298 |
| `CreatePlanCommand` | `ICommand` (CanExecute: SelectedCount > 0) | :300 (khởi tạo :197) |
| `SelectSafeCommand` | `ICommand` | :301 (khởi tạo :198) |
| `ClearSelectionCommand` | `ICommand` | :302 (khởi tạo :199) |
| `BrowseDestinationCommand` | `ICommand` | :303 (khởi tạo :200) |

#### CategoryRowViewModel (cùng file, :53-170)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Id` | `string` (get-only) | :92 |
| `Name` | `string` (get-only) | :93 |
| `Description` | `string` (get-only) | :94 |
| `SizeText` | `string` (get-only) | :95 |
| `ItemsText` | `string` (get-only) | :96 |
| `Safety` | `SafetyLevel` (get-only) | :97 |
| `SafetyText` | `string` (get-only) | :98 |
| `RequiresAdmin` | `bool` (get-only) | :99 |
| `AdminText` | `string` (get-only) | :100 |
| `Path` | `string` (get-only) | :101 |
| `BadgeText` | `string` (get-only) | :102 |
| `CanSelect` | `bool` (get-only) | :104 |
| `Items` | `ObservableCollection<ResultItemRowViewModel>` | :105 |
| `HasItems` | `bool` (get-only) | :106 |
| `DetailsCommand` | `ICommand?` (settable) | :107 |
| `ToggleExpandCommand` | `ICommand` (CanExecute: HasItems) | :108 |
| `IsExpanded` | `bool` (two-way) | :110-114 |
| `IsSelected` | `bool` (two-way, có getter phức hợp dựa trên Items) | :116-151 |

#### ResultItemRowViewModel (cùng file, :10-51)
| Property | Kiểu | Nguồn |
|---|---|---|
| `Name` | `string` (get-only) | :28 |
| `Path` | `string` (get-only) | :29 |
| `SizeBytes` | `long` (get-only) | :30 |
| `SizeText` | `string` (get-only) | :31 |
| `CategoryId` | `string` (get-only) | :32 |
| `CanSelect` | `bool` (get-only) | :33 |
| `IsSelected` | `bool` (two-way; setter chặn nếu !CanSelect) | :35-50 |

### CategoryDetailViewModel (`ViewModels/CategoryDetailViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :100-101 |
| `Category` | `ScanCategory?` (get-only) | :102 |
| `Items` | `ObservableCollection<DetailItemViewModel>` | :104 |
| `BadgeText` | `string` (get-only) | :106-125 |
| `CategoryName` | `string` (get-only) | :127 |
| `CategoryDescription` | `string` (get-only) | :128 |
| `SizeText` | `string` (get-only) | :129 |
| `ItemsText` | `string` (get-only) | :130 |
| `Safety` | `SafetyLevel` (get-only) | :131 |
| `SafetyText` | `string` (get-only) | :132 |
| `RequiresAdmin` | `bool` (get-only) | :133 |
| `PathText` | `string` (get-only) | :134 |
| `SelectedCount` | `int` (get-only) | :136 |
| `HasSelection` | `bool` (get-only) | :137 |
| `SelectedSummary` | `string` (get-only) | :138-141 |
| `StatusMessage` | `string` (setter private) | :143-147 |
| `BackCommand` | `ICommand` | :149 (khởi tạo :88) |
| `OpenFolderCommand` | `ICommand` | :150 (khởi tạo :89) |
| `AddToPlanCommand` | `ICommand` (CanExecute: HasSelection) | :151 (khởi tạo :90-92) |
| `SelectAllCommand` | `ICommand` | :152 (khởi tạo :93) |

#### DetailItemViewModel (cùng file, :12-76)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Name` | `string` (get-only) | :34 |
| `Path` | `string` (get-only) | :35 |
| `SizeText` | `string` (get-only) | :36 |
| `SizeBytes` | `long` (get-only) | :37 |
| `CanSelect` | `bool` (get-only) | :39 |
| `CanMove` | `bool` (get-only) | :40 |
| `IsSelected` | `bool` (two-way; setter chặn nếu !CanSelect) | :44-56 |
| `OpenCommand` | `ICommand` | :41 (khởi tạo :30) |
| `MoveCommand` | `ICommand` (CanExecute: CanMove) | :42 (khởi tạo :31) |

### CleanupPlanViewModel (`ViewModels/CleanupPlanViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :61-62 |
| `Actions` | `ObservableCollection<CleanupActionRowViewModel>` | :63 |
| `Warnings` | `ObservableCollection<string>` | :64 |
| `HasSelection` | `bool` (setter private) | :66-70 |
| `SelectedSummary` | `string` (setter private) | :72-76 |
| `SelectedBytesText` | `string` (setter private) | :78-82 |
| `ConfirmationWord` | `string` (get-only) | :84 |
| `ConfirmationText` | `string` (two-way) | :86-97 |
| `IsConfirmed` | `bool` (get-only) | :99-101 |
| `ApplyCommand` | `ICommand` (CanExecute: IsConfirmed) | :103 (khởi tạo :54) |
| `CancelCommand` | `ICommand` | :104 (khởi tạo :55) |

#### CleanupActionRowViewModel (cùng file, :11-40)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title` | `string` (get-only) | :25 |
| `Detail` | `string` (get-only) | :26 |
| `SizeText` | `string` (get-only) | :27 |
| `Safety` | `SafetyLevel` (get-only) | :28 |
| `SafetyText` | `string` (get-only) | :29 |
| `RequiresAdmin` | `bool` (get-only) | :30 |
| `AdminText` | `string` (get-only) | :31 |
| `WarningText` | `string` (get-only) | :32 |
| `HasWarnings` | `bool` (get-only) | :33 |
| `IsSelected` | `bool` (two-way; mặc định true) | :35-39 |

### ExecutionViewModel (`ViewModels/ExecutionViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :118-119 |
| `Steps` | `ObservableCollection<ExecutionStepRowViewModel>` | :120 |
| `IsRunning` | `bool` (setter private) | :122-133 |
| `IsFinished` | `bool` (setter private) | :135-145 |
| `Overall` | `double` (setter private) | :147-157 |
| `OverallText` | `string` (get-only) | :159 |
| `DurationText` | `string` (setter private) | :161-165 |
| `LogText` | `string` (setter private) | :167-171 |
| `CancelCommand` | `ICommand` (CanExecute: IsRunning) | :173 (khởi tạo :101) |
| `ViewReportCommand` | `ICommand` (CanExecute: IsFinished && _report != null) | :174 (khởi tạo :102-104) |

#### ExecutionStepRowViewModel (cùng file, :12-81)
| Property | Kiểu | Nguồn |
|---|---|---|
| `ActionId` | `string` (get-only) | :28 |
| `Title` | `string` (get-only) | :29 |
| `SizeText` | `string` (get-only) | :30 |
| `Status` | `StepStatus` (two-way) | :32-43 |
| `MessageKey` | `string?` (two-way) | :45-55 |
| `MessageText` | `string?` (two-way) | :57-67 |
| `StatusText` | `string` (get-only) | :69 |
| `Message` | `string` (get-only) | :70-72 |
| `StatusBrushKey` | `string` (get-only; "GreenBrush"/"AmberBrush"/"RedBrush"/"AccentBrush"/"TextMutedBrush") | :73-80 |

### ReportViewModel (`ViewModels/ReportViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :48-49 |
| `Rows` | `ObservableCollection<ReportRowViewModel>` | :50 |
| `FreedText` | `string` (get-only, auto; default "—") | :52 |
| `ActionsText` | `string` (get-only, auto; default "—") | :53 |
| `SkippedText` | `string` (get-only, auto; default "—") | :54 |
| `DurationText` | `string` (get-only, auto; default "—") | :55 |
| `ActionsValueText` | `string` (get-only, auto; default "0") | :56 |
| `StatusMessage` | `string` (setter private) | :58-62 |
| `IsPreview` | `bool` (get-only, auto) | :64 |
| `ExportCsvCommand` | `ICommand` | :66 (khởi tạo :40) |
| `ExportJsonCommand` | `ICommand` | :67 (khởi tạo :41) |
| `ExportHtmlCommand` | `ICommand` | :68 (khởi tạo :42) |
| `RescanCommand` | `ICommand` | :69 (khởi tạo :43) |

Lưu ý: các property `FreedText`, `ActionsText`, ... được implement bằng auto-property get-only và chỉ `OnPropertyChanged` thủ công trong `Load` (:88-93) — không có backing field/setter.

#### ReportRowViewModel (cùng file, :10-28) — KHÔNG phải ObservableObject
| Property | Kiểu | Nguồn |
|---|---|---|
| `Title` | `string` (get-only) | :23 |
| `SizeText` | `string` (get-only) | :24 |
| `StatusText` | `string` (get-only) | :25 |
| `Message` | `string` (get-only) | :26 |
| `Status` | `StepStatus` (get-only) | :27 |

### SettingsViewModel (`ViewModels/SettingsViewModel.cs`)
| Property/Command | Kiểu | Nguồn |
|---|---|---|
| `Title`, `Subtitle` | `string` (get-only) | :56-57 |
| `IsVietnamese` | `bool` (two-way) | :59-69 |
| `IsEnglish` | `bool` (two-way; setter chỉ nhận true → gán IsVietnamese=false) | :71-81 |
| `SkipOneDrive` | `bool` (two-way) | :83-87 |
| `SkipReparse` | `bool` (two-way) | :89-93 |
| `Parallelism` | `double` (two-way; Slider) | :95-105 |
| `ParallelismText` | `string` (get-only) | :107 |
| `Exclusions` | `string` (two-way) | :109-113 |
| `ScheduledOptions` | `IReadOnlyList<ScheduleOptionViewModel>` | :115 |
| `ScheduledScanHours` | `int` (two-way; clamp 0-24) | :117-121 |
| `AdminDismAnalyzeTimeoutMinutes` | `int` (two-way; clamp 1-240) | :123-127 |
| `AdminDismCleanupTimeoutMinutes` | `int` (two-way; clamp 1-480) | :129-133 |
| `AdminDiskCleanupTimeoutMinutes` | `int` (two-way; clamp 1-240) | :135-139 |
| `SavedMessage` | `string` (setter private) | :141-145 |
| `DataRoot` | `string` (get-only) | :147 |
| `RulesPath` | `string` (get-only) | :148 |
| `LogsPath` | `string` (get-only) | :149 |
| `SaveCommand` | `ICommand` | :151 (khởi tạo :52) |
| `OpenLogsCommand` | `ICommand` | :152 (khởi tạo :53) |

#### ScheduleOptionViewModel (`ViewModels/SettingsViewModel.cs:10`) — record
| Property | Kiểu | Nguồn |
|---|---|---|
| `Hours` | `int` | :10 |
| `Label` | `string` | :10 |

### NavItemViewModel (`ViewModels/NavItemViewModel.cs`)
| Property | Kiểu | Nguồn |
|---|---|---|
| `Key` | `string` (get-only) | :13 |
| `Icon` | `string` (get-only) | :15 |
| `Title` | `string` (get-only; = T($"Nav.{Key}")) | :17 |

## 3. Ghi chú quan trọng cho nhóm đối chiếu binding

- **Property get-only setter-private**: `Progress`, `PhaseText`, `CurrentPath`, `FilesText`, `BytesText`, `ElapsedText`, `PercentText`, `DriveLabel`, `StatusMessage`, `LastScanText`, `TotalText`, `FilesText` (Results), `DurationText`, `LogText`, `Overall`, `IsRunning`, `IsFinished`, `IsComplete`, `IsScanning`, `HasSelection`, `SelectedSummary`, `SelectedBytesText` — view KHÔNG được bind two-way vào các property này (sẽ lỗi runtime binding do setter private; binding one-way là đúng).
- **Property get-only thuần (không OnPropertyChanged khi DataContext đổi)**: `Title`/`Subtitle` của mọi ViewModel đều là get-only tính từ `LocalizationService.T` — sau khi đổi ngôn ngữ, `MainViewModel.SetLanguage`/`OnSettingsSaved` gọi `BuildViewModels()` rồi `NavigateFresh` để thay toàn bộ DataContext nên binding sẽ refresh (không phải lỗi).
- **Command dùng parameter**: `SetLanguageCommand` nhận `string` code ngôn ngữ (`MainViewModel.cs:50`); `OpenCategoryCommand` nhận `QuickWinViewModel` (`DashboardViewModel.cs:25-31`).
- **Enum để đối chiếu DataTrigger**: `ResultsFilter` (All/Safe/Caution/Dangerous/Keep — `ResultsViewModel.cs:172-179`), `SafetyLevel`, `StepStatus` (Pending/Running/Done/Skipped/Failed theo cách dùng tại `ExecutionViewModel.cs:73-80`).
- **`StatusBrushKey` trả về tên brush key** ("GreenBrush"...) — view nên dùng converter hoặc DynamicResource theo key này; kiểm tra xem các brush tương ứng có tồn tại trong Colors.xaml/Styles.xaml không (nhóm themes đối chiếu).
- **`DetailsCommand` được gán sau khi tạo row** (`ResultsViewModel.cs:314`) — binding từ DataTemplate tới `DetailsCommand` sẽ hoạt động vì DataTemplate được tạo sau khi gán (Rows chỉ chứa row sau ApplyFilter trong `Load`, :362). Không phải null-reference tại thời điểm bind.
- **`HasDriveFolders`** không có `OnPropertyChanged` khi data thay đổi — chỉ đọc một lần lúc tạo VM; nếu view bind visibility vào property này sẽ không cập nhật sau scan (đã ghi chú để nhóm views kiểm tra).
- **`ReportViewModel` các property get-only auto** chỉ `OnPropertyChanged` thủ công trong `Load` — nếu view bind ngay khi chưa Load, hiển thị "—" mặc định (không lỗi).
- **`IsDemo`** (MainViewModel) — private setter, phản ánh chế độ preview sau scan (`MainViewModel.cs:183`).

## 4. Xác nhận phạm vi đã đọc

- Đã đọc lướt: `MainWindow.xaml.cs` (không set DataContext), `App.xaml.cs` (DataContext duy nhất tại :29).
- Đã đọc toàn bộ 12 file ViewModels: MainViewModel, ScanViewModel, DashboardViewModel, ResultsViewModel (gồm CategoryRowViewModel, ResultItemRowViewModel), CategoryDetailViewModel (gồm DetailItemViewModel), CleanupPlanViewModel (gồm CleanupActionRowViewModel), ExecutionViewModel (gồm ExecutionStepRowViewModel), ReportViewModel (gồm ReportRowViewModel), SettingsViewModel (gồm ScheduleOptionViewModel), DriveOptionViewModel, QuickWinViewModel, NavItemViewModel.
- Không đọc obj/, *.g.cs; không sửa code; không chạy lệnh đổi state.
