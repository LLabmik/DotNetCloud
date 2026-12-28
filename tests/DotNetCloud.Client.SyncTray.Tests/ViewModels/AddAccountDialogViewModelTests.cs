using DotNetCloud.Client.Core.VirtualFiles;
using DotNetCloud.Client.SyncTray.Views;

namespace DotNetCloud.Client.SyncTray.Tests.ViewModels;

[TestClass]
public sealed class AddAccountDialogViewModelTests
{
    private static AddAccountDialogViewModel CreateVm(
        bool showStorageModePicker = false,
        bool supportsVirtualFiles = false,
        VirtualFileStorageMode selectedMode = VirtualFileStorageMode.DownloadAll)
    {
        var vm = new AddAccountDialogViewModel(
            "https://cloud.example.com",
            null!,
            showStorageModePicker,
            supportsVirtualFiles)
        {
            LocalFolderPath = Path.Combine(Path.GetTempPath(), "synctray-test-folder"),
            SelectedStorageMode = selectedMode,
        };

        return vm;
    }

    private static void Confirm(AddAccountDialogViewModel vm)
        => vm.SignInCommand.Execute(null);

    [TestMethod]
    public void SelectedStorageMode_DefaultsToDownloadAll()
    {
        var vm = CreateVm(showStorageModePicker: true, supportsVirtualFiles: true);

        Assert.AreEqual(VirtualFileStorageMode.DownloadAll, vm.SelectedStorageMode);
    }

    [TestMethod]
    public void Constructor_WithStoredVirtualMode_PreselectsVirtualSync()
    {
        var vm = new AddAccountDialogViewModel(
            "https://cloud.example.com", null!,
            showStorageModePicker: true, supportsVirtualFiles: true,
            initialStorageMode: VirtualFileStorageMode.FilesOnDemand);

        Assert.AreEqual(VirtualFileStorageMode.FilesOnDemand, vm.SelectedStorageMode);
    }

    [TestMethod]
    public void Constructor_WhenVirtualUnsupported_ClampsStoredModeToPhysical()
    {
        var vm = new AddAccountDialogViewModel(
            "https://cloud.example.com", null!,
            showStorageModePicker: true, supportsVirtualFiles: false,
            initialStorageMode: VirtualFileStorageMode.FilesOnDemand);

        Assert.AreEqual(VirtualFileStorageMode.DownloadAll, vm.SelectedStorageMode);
    }

    [TestMethod]
    public void Confirm_WithPickerHidden_ReturnsNullStorageMode()
    {
        var vm = CreateVm(showStorageModePicker: false, supportsVirtualFiles: true,
            selectedMode: VirtualFileStorageMode.FilesOnDemand);

        Confirm(vm);

        Assert.IsNotNull(vm.DialogResult);
        Assert.IsNull(vm.DialogResult!.StorageMode);
    }

    [TestMethod]
    public void Confirm_WithPhysicalSyncSelected_ReturnsDownloadAll()
    {
        var vm = CreateVm(showStorageModePicker: true, supportsVirtualFiles: true,
            selectedMode: VirtualFileStorageMode.DownloadAll);

        Confirm(vm);

        Assert.IsNotNull(vm.DialogResult);
        Assert.AreEqual(VirtualFileStorageMode.DownloadAll, vm.DialogResult!.StorageMode);
    }

    [TestMethod]
    public void Confirm_WithVirtualSyncSelected_ReturnsFilesOnDemand()
    {
        var vm = CreateVm(showStorageModePicker: true, supportsVirtualFiles: true,
            selectedMode: VirtualFileStorageMode.FilesOnDemand);

        Confirm(vm);

        Assert.IsNotNull(vm.DialogResult);
        Assert.AreEqual(VirtualFileStorageMode.FilesOnDemand, vm.DialogResult!.StorageMode);
    }

    [TestMethod]
    public void Confirm_WhenVirtualUnsupported_DoesNotReturnFilesOnDemand()
    {
        var vm = CreateVm(showStorageModePicker: true, supportsVirtualFiles: false,
            selectedMode: VirtualFileStorageMode.FilesOnDemand);

        Confirm(vm);

        Assert.IsNotNull(vm.DialogResult);
        Assert.AreEqual(VirtualFileStorageMode.DownloadAll, vm.DialogResult!.StorageMode);
    }
}
