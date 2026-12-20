using LensOffload.Core.Models;
using LensOffload.Core.Services;
using Xunit;

namespace LensOffload.Tests;

public class CardDetectionServiceTests
{
    private readonly CardDetectionService _detector = new();

    [Theory]
    [InlineData("CHIPFANCER CFB 512GB USB Device", "CHIPFANCER")]
    [InlineData("ZTYLUS CFexpress Type B Reader", "ZTYLUS")]
    [InlineData("TOPSSD CFexpress 1TB NVMe", "TOPSSD")]
    [InlineData("EXASCEND Essential CFexpress 512GB", "至誉科技")]
    [InlineData("至誉科技 CFB Pro 256GB", "至誉科技")]
    public void DedicatedCfbBrands_RecognizedEvenAsUsbFixedDisk(string diskModel, string expectedBrand)
    {
        var (card, ignored) = _detector.EvaluateDriveCandidate(
            driveLetter: "E:\\",
            volumeLabel: "NIKON Z 8",
            fileSystem: "exFAT",
            totalSizeBytes: 512L * 1024 * 1024 * 1024,
            freeSpaceBytes: 200L * 1024 * 1024 * 1024,
            driveType: DriveType.Fixed,
            busType: 7, // USB
            busName: "USB",
            removableMedia: false,
            diskModel: diskModel,
            pnpId: "USBSTOR\\DISK&VEN_CFB",
            diskNumber: 2,
            preScannedCameraDirs: new List<string> { "DCIM" },
            preScannedHasCameraDcimSubfolder: true);

        Assert.Null(ignored);
        Assert.NotNull(card);
        Assert.Equal(CardMediaKind.CfExpressTypeB, card!.MediaKind);
        Assert.Equal(expectedBrand, card.BrandTag);
    }

    [Theory]
    [InlineData("SanDisk Extreme PRO SDXC UHS-II", "SanDisk")]
    [InlineData("Kingston Canvas React Plus SD", "Kingston")]
    [InlineData("SAMSUNG PRO Plus SDXC Card Reader", "Samsung")]
    [InlineData("Lexar Professional RW450 SD Reader", "Lexar")]
    public void DedicatedSdBrands_RecognizedWithCameraDirs(string diskModel, string expectedBrand)
    {
        var (card, ignored) = _detector.EvaluateDriveCandidate(
            driveLetter: "F:\\",
            volumeLabel: "EOS_DIGITAL",
            fileSystem: "exFAT",
            totalSizeBytes: 128L * 1024 * 1024 * 1024,
            freeSpaceBytes: 60L * 1024 * 1024 * 1024,
            driveType: DriveType.Removable,
            busType: 7,
            busName: "USB",
            removableMedia: true,
            diskModel: diskModel,
            pnpId: "USBSTOR\\DISK&VEN_SD",
            diskNumber: 3,
            preScannedCameraDirs: new List<string> { "DCIM" },
            preScannedHasCameraDcimSubfolder: true);

        Assert.Null(ignored);
        Assert.NotNull(card);
        Assert.Equal(CardMediaKind.SdCard, card!.MediaKind);
        Assert.Equal(expectedBrand, card.BrandTag);
    }

    [Theory]
    [InlineData("WD My Passport 2626 USB Device", "exFAT", 2000L)]
    [InlineData("Seagate Expansion Portable SCSI Disk", "NTFS", 4000L)]
    [InlineData("Samsung PSSD T7 Shield USB Device", "exFAT", 2000L)]
    [InlineData("SanDisk Extreme 55AE Portable SSD", "exFAT", 2000L)]
    [InlineData("Generic USB 3.0 External HDD", "NTFS", 1000L)]
    [InlineData("Generic NVMe USB Enclosure", "exFAT", 8000L)]
    public void ExternalHddAndPortableSsd_StrictlyExcluded(string diskModel, string fs, long sizeGb)
    {
        var (card, ignored) = _detector.EvaluateDriveCandidate(
            driveLetter: "G:\\",
            volumeLabel: "BACKUP",
            fileSystem: fs,
            totalSizeBytes: sizeGb * 1024L * 1024 * 1024,
            freeSpaceBytes: 500L * 1024 * 1024 * 1024,
            driveType: DriveType.Fixed,
            busType: 7,
            busName: "USB",
            removableMedia: false,
            diskModel: diskModel,
            pnpId: "USBSTOR\\DISK",
            diskNumber: 4,
            preScannedCameraDirs: new List<string>(),
            preScannedHasCameraDcimSubfolder: false);

        Assert.Null(card);
        Assert.NotNull(ignored);
        Assert.Equal(IgnoredDriveCategory.ExternalHddOrSsd, ignored!.Category);
    }

    [Theory]
    [InlineData("Kingston DataTraveler 3.0 USB Device", "FAT32")]
    [InlineData("SanDisk Ultra Fit 3.2Gen1 USB Device", "exFAT")]
    [InlineData("Samsung BAR Plus USB Flash Drive", "exFAT")]
    [InlineData("Generic USB Flash Disk", "FAT32")]
    public void OrdinaryUsbFlashDrives_StrictlyExcluded(string diskModel, string fs)
    {
        var (card, ignored) = _detector.EvaluateDriveCandidate(
            driveLetter: "H:\\",
            volumeLabel: "WORK_USB",
            fileSystem: fs,
            totalSizeBytes: 64L * 1024 * 1024 * 1024,
            freeSpaceBytes: 30L * 1024 * 1024 * 1024,
            driveType: DriveType.Removable,
            busType: 7,
            busName: "USB",
            removableMedia: true,
            diskModel: diskModel,
            pnpId: "USBSTOR\\DISK",
            diskNumber: 5,
            preScannedCameraDirs: new List<string>(),
            preScannedHasCameraDcimSubfolder: false);

        Assert.Null(card);
        Assert.NotNull(ignored);
        Assert.Equal(IgnoredDriveCategory.UsbFlashDrive, ignored!.Category);
    }

    [Fact]
    public void GenericRemovableUsbWithoutCameraFolders_ExcludedAsUsbFlashDrive()
    {
        var (card, ignored) = _detector.EvaluateDriveCandidate(
            driveLetter: "I:\\",
            volumeLabel: "DOCS",
            fileSystem: "exFAT",
            totalSizeBytes: 64L * 1024 * 1024 * 1024,
            freeSpaceBytes: 40L * 1024 * 1024 * 1024,
            driveType: DriveType.Removable,
            busType: 7,
            busName: "USB",
            removableMedia: true,
            diskModel: "SanDisk Generic Storage",
            pnpId: "USBSTOR\\DISK",
            diskNumber: 6,
            preScannedCameraDirs: new List<string>(),
            preScannedHasCameraDcimSubfolder: false);

        Assert.Null(card);
        Assert.NotNull(ignored);
        Assert.Equal(IgnoredDriveCategory.UsbFlashDrive, ignored!.Category);
    }
}
