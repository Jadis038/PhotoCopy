using LensOffload.Core.Models;
using LensOffload.Core.Services;
using Xunit;

namespace LensOffload.Tests;

public class FolderAndCopyWorkflowTests
{
    [Fact]
    public void FormatEventFolderName_MatchesExactRequestedFormat()
    {
        Assert.Equal("2026年1月1日活动", SettingsService.FormatEventFolderName(new DateTime(2026, 1, 1)));
        Assert.Equal("2026年12月20日活动", SettingsService.FormatEventFolderName(new DateTime(2026, 12, 20)));
    }

    [Fact]
    public async Task EndToEnd_MultiDevice_RcloneCopyVerifyAndSafeDelete()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "LensOffloadE2E_" + Guid.NewGuid().ToString("N"));
        string fakeCard = Path.Combine(tempRoot, "FakeCard");
        string outputBase = Path.Combine(tempRoot, "Desktop");
        Directory.CreateDirectory(Path.Combine(fakeCard, "DCIM", "100NCZ_8"));
        Directory.CreateDirectory(Path.Combine(fakeCard, "PRIVATE", "M4ROOT", "CLIP"));
        Directory.CreateDirectory(outputBase);

        try
        {
            DateTime today = DateTime.Today;

            // Today's Nikon Z8 video (binary atom contains NIKON Z 8)
            string z8File = Path.Combine(fakeCard, "DCIM", "100NCZ_8", "DSC_0001.MOV");
            File.WriteAllBytes(z8File, System.Text.Encoding.ASCII.GetBytes("FAKE_MOV_HEADER_NIKON Z 8_PAYLOAD_1234567890"));
            File.SetLastWriteTime(z8File, today.AddHours(10));

            // Today's Sony α6700 video + XML sidecar
            string sonyFile = Path.Combine(fakeCard, "PRIVATE", "M4ROOT", "CLIP", "C0001.MP4");
            string sonyXml = Path.Combine(fakeCard, "PRIVATE", "M4ROOT", "CLIP", "C0001M01.XML");
            File.WriteAllBytes(sonyFile, System.Text.Encoding.ASCII.GetBytes("FAKE_SONY_XAVC_VIDEO_STREAM_DATA"));
            File.WriteAllText(sonyXml, "<NonRealTimeMeta><Device manufacturer=\"Sony\" modelName=\"ILCE-6700\"/></NonRealTimeMeta>");
            File.SetLastWriteTime(sonyFile, today.AddHours(11));

            // Yesterday's file (should NOT be copied when filtering today)
            string oldFile = Path.Combine(fakeCard, "DCIM", "100NCZ_8", "OLD_9999.MOV");
            File.WriteAllBytes(oldFile, System.Text.Encoding.ASCII.GetBytes("OLD_FILE_DATA_NIKON Z 8"));
            File.SetLastWriteTime(oldFile, today.AddDays(-2));

            var rclonePath = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "engine", "rclone.exe"));
            var copyEngine = new RcloneCopyEngine(rclonePath);
            Assert.True(copyEngine.IsEngineAvailable, $"rclone.exe not found at {rclonePath}");

            var orchestrator = new OffloadOrchestrator(copyEngine: copyEngine);
            var settings = new AppSettings
            {
                BaseOutputDirectory = outputBase,
                VerifyAfterCopy = true,
                HashAlgorithm = VerifyHashAlgorithm.XXH3,
                AutoDeleteSourceAfterVerify = false,
                AutoEjectInMultiDeviceMode = false // skip real PnP eject on temp dir
            };

            var fakeCardInfo = new CardDriveInfo
            {
                DriveLetter = fakeCard,
                VolumeLabel = "TEST_CFB",
                MediaKind = CardMediaKind.CfExpressTypeB
            };

            var result = await orchestrator.ExecuteOffloadAsync(fakeCardInfo, EventMode.MultiDevice, settings, today);

            Assert.True(result.Success, result.SummaryMessage);
            Assert.Equal(2, result.TotalFilesFound);
            Assert.Equal(2, result.VerifiedCount);
            Assert.Equal(0, result.FailedCount);
            Assert.Contains("Z8", result.CreatedModelFolders);
            Assert.Contains("α6700", result.CreatedModelFolders);

            string eventDir = SettingsService.GetEventOutputDirectory(settings, today);
            Assert.True(File.Exists(Path.Combine(eventDir, "Z8", "DSC_0001.MOV")));
            Assert.True(File.Exists(Path.Combine(eventDir, "α6700", "C0001.MP4")));
            Assert.False(File.Exists(Path.Combine(eventDir, "Z8", "OLD_9999.MOV")));

            // Verify one-click delete removes ONLY verified originals
            int deleted = RcloneCopyEngine.DeleteVerifiedSourceFiles(result.Files);
            Assert.Equal(2, deleted);
            Assert.False(File.Exists(z8File));
            Assert.False(File.Exists(sonyFile));
            Assert.True(File.Exists(oldFile)); // Yesterday's file untouched!
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }
}
