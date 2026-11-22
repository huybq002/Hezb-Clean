using HezbClean.App.ViewModels;
using HezbClean.Core.Models;
using Xunit;

namespace HezbClean.Tests;

public sealed class MoveTabTests
{
    private static ScanCategory DriveFolder(string name, long bytes)
    {
        var path = @"D:\" + name;
        return new ScanCategory(
            "drive:" + name, name, "Cat.DriveFolder.Desc", bytes, 3,
            SafetyLevel.Caution, false, path,
            new[] { new ScanItem(name, path, bytes) });
    }

    private static ScanCategory Temp()
        => new("temp", "Cat.Temp.Name", "Cat.Temp.Desc", 100, 1, SafetyLevel.Safe, false,
            @"C:\Temp", new[] { new ScanItem("Temp", @"C:\Temp", 100) });

    private static ScanResult Result(params ScanCategory[] categories)
        => new("D:", DateTimeOffset.Now, DateTimeOffset.Now, categories.Sum(c => c.SizeBytes), 10, categories);

    [Fact]
    public void MoveTab_lists_only_drive_folders()
    {
        var vm = new MoveViewModel(@"E:\moved");
        vm.Load(Result(DriveFolder("Games", 500), DriveFolder("Photos", 300), Temp()));

        Assert.Equal(2, vm.Items.Count);
        Assert.All(vm.Items, item => Assert.StartsWith("drive:", item.Category.Id));
    }

    [Fact]
    public void Results_tab_no_longer_shows_drive_folders()
    {
        var vm = new ResultsViewModel();
        vm.Load(Result(DriveFolder("Games", 500), Temp()));

        Assert.Single(vm.Rows);
        Assert.Equal("temp", vm.Rows[0].Id);
    }

    [Fact]
    public void CreatePlan_requires_selection_and_valid_destination()
    {
        var vm = new MoveViewModel(@"E:\moved");
        vm.Load(Result(DriveFolder("Games", 500)));
        Assert.False(vm.CreatePlanCommand.CanExecute(null));

        vm.Items[0].IsSelected = true;
        Assert.True(vm.CreatePlanCommand.CanExecute(null));
        Assert.Equal(1, vm.SelectedCount);
        Assert.Equal(500, vm.SelectedBytes);

        vm.Destination = @"E:\";
        Assert.False(vm.DestinationValid);
        Assert.False(vm.CreatePlanCommand.CanExecute(null));
    }

    [Fact]
    public void BuildActions_creates_move_actions_to_destination()
    {
        var vm = new MoveViewModel(@"E:\moved");
        vm.Load(Result(DriveFolder("Games", 500), DriveFolder("Photos", 300)));
        vm.Destination = @"F:\store";
        vm.Items[0].IsSelected = true;

        IReadOnlyList<CleanupAction>? planned = null;
        vm.CreatePlanRequested += (actions, _) => planned = actions;
        vm.CreatePlanCommand.Execute(null);

        var action = Assert.Single(planned!);
        Assert.Equal("move", action.Kind);
        Assert.Equal(@"F:\store", action.Command);
        Assert.Equal(new[] { @"D:\Games" }, action.Targets);
    }

    [Fact]
    public void SelectAll_and_Clear_update_summary()
    {
        var vm = new MoveViewModel(@"E:\moved");
        vm.Load(Result(DriveFolder("Games", 500), DriveFolder("Photos", 300)));

        vm.SelectAllCommand.Execute(null);
        Assert.Equal(2, vm.SelectedCount);
        Assert.Equal(800, vm.SelectedBytes);

        vm.ClearSelectionCommand.Execute(null);
        Assert.Equal(0, vm.SelectedCount);
    }

    [Fact]
    public void Empty_state_differs_before_and_after_scan()
    {
        var vm = new MoveViewModel(@"E:\moved");
        Assert.Equal("Move.NoScan", vm.EmptyStateText);

        vm.Load(Result(Temp()));
        Assert.False(vm.HasItems);
        Assert.Equal("Move.Empty", vm.EmptyStateText);
    }
}
