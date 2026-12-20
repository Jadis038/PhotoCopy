using LensOffload.Core.Services;
using Xunit;

namespace LensOffload.Tests;

public class CameraModelResolverTests
{
    private readonly CameraModelResolver _resolver = new();

    [Theory]
    [InlineData("NIKON Z 8", "Z8")]
    [InlineData("Z 8", "Z8")]
    [InlineData("Canon EOS 5D Mark III", "5D3")]
    [InlineData("EOS 5D Mark III", "5D3")]
    [InlineData("DJI Osmo Action 4", "Action4")]
    [InlineData("OSMO ACTION 4", "Action4")]
    [InlineData("AC003", "Action4")]
    [InlineData("DJI Osmo Pocket 3", "Pocket3")]
    [InlineData("OSMO POCKET 3", "Pocket3")]
    [InlineData("OT310", "Pocket3")]
    [InlineData("ILCE-6700", "α6700")]
    [InlineData("SONY ILCE-6700", "α6700")]
    [InlineData("NIKON Z6_3", "Z63")]
    [InlineData("NIKON Z 6III", "Z63")]
    [InlineData("DJI Air 3S", "Air3S")]
    [InlineData("FC9113", "Air3S")]
    [InlineData("Canon EOS R5 Mark II", "R52")]
    [InlineData("ILCE-7M4", "α7M4")]
    [InlineData("ILME-FX3", "FX3")]
    [InlineData("DC-S5M2X", "S5M2X")]
    [InlineData("X-T5", "XT5")]
    [InlineData("HERO13 Black", "Hero13")]
    public void NormalizeCameraModel_ReturnsExpectedConciseName(string rawModel, string expected)
    {
        var actual = _resolver.NormalizeCameraModel(rawModel);
        Assert.Equal(expected, actual);
    }

    [Fact]
    public void CustomAliases_OverrideBuiltInMapping()
    {
        var resolver = new CameraModelResolver(new Dictionary<string, string>
        {
            ["MY-CAM-99"] = "Cam99",
            ["NIKON Z 8"] = "Z8_主机"
        });

        Assert.Equal("Cam99", resolver.NormalizeCameraModel("MY-CAM-99"));
        Assert.Equal("Z8_主机", resolver.NormalizeCameraModel("NIKON Z 8"));
    }

    [Fact]
    public void InspectFile_ReadsSonySidecarXmlForVideo()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LensOffloadTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string mp4 = Path.Combine(tempDir, "C0001.MP4");
            string xml = Path.Combine(tempDir, "C0001M01.XML");
            File.WriteAllBytes(mp4, new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 });
            File.WriteAllText(xml, """
                <?xml version="1.0" encoding="UTF-8"?>
                <NonRealTimeMeta xmlns="urn:schemas-professionalDisc:nonRealTimeMeta:ver.2.00">
                  <Device manufacturer="Sony" modelName="ILCE-6700" serialNo="123456"/>
                </NonRealTimeMeta>
                """);

            var (raw, shortName, _) = _resolver.InspectFile(mp4);
            Assert.Equal("ILCE-6700", raw);
            Assert.Equal("α6700", shortName);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }

    [Fact]
    public void InspectFile_ReadsDjiModelFromVideoBinaryAtom()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "LensOffloadTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string mp4 = Path.Combine(tempDir, "DJI_20260101_0001.MP4");
            var fakePayload = System.Text.Encoding.ASCII.GetBytes("\0\0ftypmp42\0\0\0\0udta\0\0DJI Osmo Pocket 3\0\0");
            File.WriteAllBytes(mp4, fakePayload);

            var (_, shortName, _) = _resolver.InspectFile(mp4);
            Assert.Equal("Pocket3", shortName);
        }
        finally
        {
            Directory.Delete(tempDir, true);
        }
    }
}
