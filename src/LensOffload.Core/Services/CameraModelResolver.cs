using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using MetadataExtractor;
using MetadataExtractor.Formats.Exif;
using MetadataExtractor.Formats.QuickTime;
using MetadataExtractor.Formats.Xmp;

namespace LensOffload.Core.Services;

/// <summary>
/// Extracts camera model from photos (JPEG/HEIF/RAW) and videos (MP4/MOV/MXF/Sony XML/DJI atoms)
/// and normalizes it to concise photographer-friendly folder names
/// such as: Z8, 5D3, Action4, Pocket3, α6700, Z63, Air3S.
/// </summary>
public class CameraModelResolver
{
    private static readonly Dictionary<string, string> ExactModelMap = new(StringComparer.OrdinalIgnoreCase)
    {
        // --- Nikon ---
        ["NIKON Z 8"] = "Z8",
        ["Z 8"] = "Z8",
        ["NIKON Z8"] = "Z8",
        ["NIKON Z 9"] = "Z9",
        ["Z 9"] = "Z9",
        ["NIKON Z9"] = "Z9",
        ["NIKON Z6_3"] = "Z63",
        ["NIKON Z 6_3"] = "Z63",
        ["NIKON Z 6III"] = "Z63",
        ["NIKON Z 6 III"] = "Z63",
        ["Z6_3"] = "Z63",
        ["Z 6III"] = "Z63",
        ["NIKON Z6_2"] = "Z62",
        ["NIKON Z 6_2"] = "Z62",
        ["NIKON Z 6II"] = "Z62",
        ["Z6_2"] = "Z62",
        ["NIKON Z7_2"] = "Z72",
        ["NIKON Z 7_2"] = "Z72",
        ["NIKON Z 7II"] = "Z72",
        ["Z7_2"] = "Z72",
        ["NIKON Z 6"] = "Z6",
        ["NIKON Z 7"] = "Z7",
        ["NIKON Z 5"] = "Z5",
        ["NIKON Z5_2"] = "Z52",
        ["NIKON Z 5II"] = "Z52",
        ["NIKON Z f"] = "Zf",
        ["NIKON Z fc"] = "Zfc",
        ["NIKON Z 50"] = "Z50",
        ["NIKON Z50_2"] = "Z502",
        ["NIKON Z 50II"] = "Z502",
        ["NIKON Z 30"] = "Z30",
        ["NIKON D850"] = "D850",
        ["NIKON D780"] = "D780",
        ["NIKON D750"] = "D750",
        ["NIKON D6"] = "D6",
        ["NIKON D5"] = "D5",
        ["NIKON D4S"] = "D4S",

        // --- Canon ---
        ["Canon EOS 5D Mark III"] = "5D3",
        ["EOS 5D Mark III"] = "5D3",
        ["Canon EOS 5D Mark IV"] = "5D4",
        ["EOS 5D Mark IV"] = "5D4",
        ["Canon EOS 5D Mark II"] = "5D2",
        ["Canon EOS 5DS"] = "5DS",
        ["Canon EOS 5DS R"] = "5DSR",
        ["Canon EOS 6D Mark II"] = "6D2",
        ["Canon EOS 6D"] = "6D",
        ["Canon EOS-1D X Mark III"] = "1DX3",
        ["Canon EOS-1D X Mark II"] = "1DX2",
        ["Canon EOS R5 Mark II"] = "R52",
        ["Canon EOS R5m2"] = "R52",
        ["Canon EOS R5"] = "R5",
        ["Canon EOS R5 C"] = "R5C",
        ["Canon EOS R6 Mark II"] = "R62",
        ["Canon EOS R6m2"] = "R62",
        ["Canon EOS R6"] = "R6",
        ["Canon EOS R3"] = "R3",
        ["Canon EOS R1"] = "R1",
        ["Canon EOS R8"] = "R8",
        ["Canon EOS R7"] = "R7",
        ["Canon EOS R10"] = "R10",
        ["Canon EOS R50"] = "R50",
        ["Canon EOS R"] = "EOSR",
        ["Canon EOS RP"] = "RP",
        ["Canon EOS C70"] = "C70",
        ["Canon EOS C80"] = "C80",
        ["Canon EOS C400"] = "C400",

        // --- Sony ---
        ["ILCE-6700"] = "α6700",
        ["SONY ILCE-6700"] = "α6700",
        ["ILCE-6600"] = "α6600",
        ["ILCE-6400"] = "α6400",
        ["ILCE-6300"] = "α6300",
        ["ILCE-6100"] = "α6100",
        ["ILCE-6000"] = "α6000",
        ["ILCE-7M5"] = "α7M5",
        ["ILCE-7M4"] = "α7M4",
        ["ILCE-7M3"] = "α7M3",
        ["ILCE-7M2"] = "α7M2",
        ["ILCE-7RM5"] = "α7R5",
        ["ILCE-7RM4"] = "α7R4",
        ["ILCE-7RM4A"] = "α7R4",
        ["ILCE-7RM3"] = "α7R3",
        ["ILCE-7RM3A"] = "α7R3",
        ["ILCE-7SM3"] = "α7S3",
        ["ILCE-7SM2"] = "α7S2",
        ["ILCE-7CM2"] = "α7C2",
        ["ILCE-7CR"] = "α7CR",
        ["ILCE-7C"] = "α7C",
        ["ILCE-1"] = "α1",
        ["ILCE-1M2"] = "α1M2",
        ["ILCE-9M3"] = "α9M3",
        ["ILCE-9M2"] = "α9M2",
        ["ILCE-9"] = "α9",
        ["ILME-FX3"] = "FX3",
        ["ILME-FX3A"] = "FX3",
        ["ILME-FX30"] = "FX30",
        ["ILME-FX6"] = "FX6",
        ["ILME-FX6V"] = "FX6",
        ["ILME-FX2"] = "FX2",
        ["ZV-E1"] = "ZVE1",
        ["ZV-E10"] = "ZVE10",
        ["ZV-E10M2"] = "ZVE10M2",
        ["ZV-1M2"] = "ZV1M2",

        // --- DJI (Action / Pocket / Drones & internal product codes) ---
        ["Osmo Action 4"] = "Action4",
        ["OSMO ACTION 4"] = "Action4",
        ["DJI Osmo Action 4"] = "Action4",
        ["DJI OsmoAction4"] = "Action4",
        ["OsmoAction4"] = "Action4",
        ["AC003"] = "Action4",
        ["Osmo Action 5 Pro"] = "Action5Pro",
        ["DJI Osmo Action 5 Pro"] = "Action5Pro",
        ["DJI OsmoAction5Pro"] = "Action5Pro",
        ["OsmoAction5Pro"] = "Action5Pro",
        ["AC004"] = "Action5Pro",
        ["Osmo Action 3"] = "Action3",
        ["DJI Osmo Action 3"] = "Action3",
        ["AC002"] = "Action3",
        ["Osmo Pocket 3"] = "Pocket3",
        ["OSMO POCKET 3"] = "Pocket3",
        ["DJI Osmo Pocket 3"] = "Pocket3",
        ["DJI OsmoPocket3"] = "Pocket3",
        ["OsmoPocket3"] = "Pocket3",
        ["OT310"] = "Pocket3",
        ["Osmo Pocket 2"] = "Pocket2",
        ["DJI Pocket 2"] = "Pocket2",
        ["OT210"] = "Pocket2",
        ["DJI Air 3S"] = "Air3S",
        ["Air 3S"] = "Air3S",
        ["AIR 3S"] = "Air3S",
        ["FC9113"] = "Air3S",
        ["DJI Air 3"] = "Air3",
        ["Air 3"] = "Air3",
        ["FC8282"] = "Air3",
        ["DJI Air 2S"] = "Air2S",
        ["FC3411"] = "Air2S",
        ["DJI Mavic 4 Pro"] = "Mavic4Pro",
        ["DJI Mavic 3 Pro"] = "Mavic3Pro",
        ["L2D-20c"] = "Mavic3",
        ["DJI Mavic 3"] = "Mavic3",
        ["DJI Mini 4 Pro"] = "Mini4Pro",
        ["FC8482"] = "Mini4Pro",
        ["DJI Mini 3 Pro"] = "Mini3Pro",
        ["FC3582"] = "Mini3Pro",
        ["DJI Avata 2"] = "Avata2",
        ["FC8671"] = "Avata2",
        ["DJI Flip"] = "Flip",
        ["DJI Neo"] = "Neo",

        // --- Fujifilm ---
        ["X-T5"] = "XT5",
        ["X-T4"] = "XT4",
        ["X-T50"] = "XT50",
        ["X-H2S"] = "XH2S",
        ["X-H2"] = "XH2",
        ["X-S20"] = "XS20",
        ["X-S10"] = "XS10",
        ["X100VI"] = "X100VI",
        ["X100V"] = "X100V",
        ["X-M5"] = "XM5",
        ["GFX100 II"] = "GFX100II",
        ["GFX100S II"] = "GFX100S2",
        ["GFX100S"] = "GFX100S",

        // --- Panasonic Lumix ---
        ["DC-S5M2"] = "S5M2",
        ["DC-S5M2X"] = "S5M2X",
        ["DC-S9"] = "S9",
        ["DC-S1RM2"] = "S1R2",
        ["DC-GH7"] = "GH7",
        ["DC-GH6"] = "GH6",
        ["DC-G9M2"] = "G9M2",

        // --- Insta360 / GoPro / Leica / Hasselblad ---
        ["Insta360 Ace Pro 2"] = "AcePro2",
        ["Insta360 Ace Pro"] = "AcePro",
        ["Insta360 X5"] = "X5",
        ["Insta360 X4"] = "X4",
        ["Insta360 X3"] = "X3",
        ["Insta360 GO 3S"] = "GO3S",
        ["HERO13 Black"] = "Hero13",
        ["HERO12 Black"] = "Hero12",
        ["HERO11 Black"] = "Hero11",
        ["LEICA Q3"] = "Q3",
        ["LEICA SL3"] = "SL3",
        ["LEICA M11"] = "M11",
        ["X2D 100C"] = "X2D",
    };

    // Binary/text signature patterns for scanning video headers/trailers when standard EXIF is absent
    private static readonly (Regex Pattern, Func<Match, string> Extractor)[] BinaryVideoPatterns =
    {
        // Sony NonRealTimeMeta XML embedded inside MP4 uuid box
        (new Regex(@"modelName\s*=\s*""([^""]{2,40})""", RegexOptions.Compiled | RegexOptions.IgnoreCase), m => m.Groups[1].Value),
        // DJI model tokens in MP4/MOV atoms (udta / meta / djmd / ©swr / ©mdl)
        (new Regex(@"(?:DJI[\s_-]*)?(Osmo\s*Action\s*5\s*Pro|Osmo\s*Action\s*[345]|OsmoAction[345](?:Pro)?|Osmo\s*Pocket\s*[23]|OsmoPocket[23]|Air\s*3S|Air\s*3|Air\s*2S|Mavic\s*[34]\s*Pro|Mavic\s*3|Mini\s*[34]\s*Pro|Avata\s*2|DJI\s*Flip|DJI\s*Neo)", RegexOptions.Compiled | RegexOptions.IgnoreCase), m => m.Groups[1].Value),
        // DJI internal firmware/model codes
        (new Regex(@"\b(OT310|OT210|AC004|AC003|AC002|FC9113|FC8282|FC8482|FC3582|FC8671|FC3411)\b", RegexOptions.Compiled), m => m.Groups[1].Value),
        // Nikon / Canon / Sony / Panasonic / Fujifilm / GoPro / Insta360 strings in QuickTime atoms
        (new Regex(@"(NIKON\s+Z\s*(?:[0-9]{1,2}(?:_[23]|III|II)?|fc|f)|NIKON\s+D[0-9]{1,4}[a-zA-Z]?)(?![0-9a-zA-Z])", RegexOptions.Compiled | RegexOptions.IgnoreCase), m => m.Groups[1].Value),
        (new Regex(@"(Canon\s+EOS(?:-[0-9A-Z]+|\s+[0-9A-Za-z]+(?:\s+Mark\s+[IVX]+|\s+C)?))", RegexOptions.Compiled | RegexOptions.IgnoreCase), m => m.Groups[1].Value),
        (new Regex(@"\b(ILCE-[0-9A-Z]+|ILME-[0-9A-Z]+|ZV-[0-9A-Z]+)\b", RegexOptions.Compiled), m => m.Groups[1].Value),
        (new Regex(@"\b(DC-[A-Z0-9]+)\b", RegexOptions.Compiled), m => m.Groups[1].Value),
        (new Regex(@"(Insta360\s+(?:Ace\s*Pro\s*2|Ace\s*Pro|X[345]|GO\s*3S))", RegexOptions.Compiled | RegexOptions.IgnoreCase), m => m.Groups[1].Value),
        (new Regex(@"(HERO1[0-9]\s*Black)", RegexOptions.Compiled | RegexOptions.IgnoreCase), m => m.Groups[1].Value),
    };

    private readonly Dictionary<string, string> _customAliases;

    public CameraModelResolver(IDictionary<string, string>? customAliases = null)
    {
        _customAliases = customAliases != null
            ? new Dictionary<string, string>(customAliases, StringComparer.OrdinalIgnoreCase)
            : new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
    }

    public (string? RawModel, string ShortModel, DateTime? ExifCaptureTime) InspectFile(string filePath)
    {
        string? rawModel = null;
        DateTime? captureTime = null;
        string ext = Path.GetExtension(filePath).ToLowerInvariant();

        // 1. Try MetadataExtractor (handles JPEG, HEIF, DNG, NEF, CR2, CR3, ARW, RAF, ORF, RW2, MOV, MP4)
        try
        {
            var directories = ImageMetadataReader.ReadMetadata(filePath);

            var ifd0 = directories.OfType<ExifIfd0Directory>().FirstOrDefault();
            rawModel = ifd0?.GetDescription(ExifDirectoryBase.TagModel)?.Trim();

            var subIfd = directories.OfType<ExifSubIfdDirectory>().FirstOrDefault();
            if (subIfd != null && subIfd.TryGetDateTime(ExifDirectoryBase.TagDateTimeOriginal, out var dtOrig) && dtOrig.Year >= 2000)
            {
                captureTime = dtOrig;
            }
            else if (ifd0 != null && ifd0.TryGetDateTime(ExifDirectoryBase.TagDateTime, out var dt0) && dt0.Year >= 2000)
            {
                captureTime = dt0;
            }

            if (string.IsNullOrWhiteSpace(rawModel))
            {
                // Check XMP (often populated by DJI / Adobe / Sony)
                foreach (var xmp in directories.OfType<XmpDirectory>())
                {
                    var props = xmp.GetXmpProperties();
                    if (props.TryGetValue("tiff:Model", out var xm) && !string.IsNullOrWhiteSpace(xm))
                    {
                        rawModel = xm.Trim();
                        break;
                    }
                    if (props.TryGetValue("drone-dji:Model", out var dm) && !string.IsNullOrWhiteSpace(dm))
                    {
                        rawModel = dm.Trim();
                        break;
                    }
                }
            }

            if (string.IsNullOrWhiteSpace(rawModel))
            {
                // Check QuickTime / MP4 metadata directories
                foreach (var qt in directories.OfType<QuickTimeMetadataHeaderDirectory>())
                {
                    foreach (var tag in qt.Tags)
                    {
                        var name = tag.Name?.ToLowerInvariant() ?? "";
                        if (name.Contains("model") || name.Contains("product") || name.Contains("software") || name.Contains("encoder"))
                        {
                            var val = tag.Description?.Trim();
                            if (!string.IsNullOrWhiteSpace(val) && !IsGenericSoftwareString(val))
                            {
                                rawModel = val;
                                break;
                            }
                        }
                    }
                    if (!string.IsNullOrWhiteSpace(rawModel)) break;
                }
            }
        }
        catch
        {
            // Some cinema/RAW/video formats aren't parsed by MetadataExtractor; fall through to sidecar & binary inspection.
        }

        // 2. For videos, check Sony XML sidecar (e.g. C0001.MP4 -> C0001M01.XML)
        if (string.IsNullOrWhiteSpace(rawModel) && MediaScannerService.IsVideoExtension(ext))
        {
            rawModel = TryReadSonySidecarXmlModel(filePath);
        }

        // 3. For videos (or RAWs without standard EXIF), perform bounded binary header/trailer scan (first 256KB + last 256KB)
        if (string.IsNullOrWhiteSpace(rawModel) && (MediaScannerService.IsVideoExtension(ext) || ext is ".cr3" or ".nef" or ".arw" or ".braw" or ".nev"))
        {
            rawModel = TryScanBinaryForModelToken(filePath);
        }

        string shortModel = NormalizeCameraModel(rawModel);
        return (rawModel, shortModel, captureTime);
    }

    /// <summary>
    /// Normalizes a raw camera model string into a clean, short model name:
    /// e.g., "NIKON Z 8" -> "Z8", "Canon EOS 5D Mark III" -> "5D3",
    /// "DJI Osmo Action 4" -> "Action4", "DJI Osmo Pocket 3" -> "Pocket3",
    /// "ILCE-6700" -> "α6700", "NIKON Z6_3" -> "Z63", "DJI Air 3S" -> "Air3S".
    /// </summary>
    public string NormalizeCameraModel(string? rawModel)
    {
        if (string.IsNullOrWhiteSpace(rawModel))
            return "未知机型";

        string cleaned = Regex.Replace(rawModel.Trim().Trim('\0'), @"\s+", " ");
        if (string.IsNullOrWhiteSpace(cleaned))
            return "未知机型";

        // 1. User custom alias override first
        if (_customAliases.TryGetValue(cleaned, out var customHit))
            return SanitizeFolderName(customHit);

        // 2. Exact built-in canonical mapping
        if (ExactModelMap.TryGetValue(cleaned, out var exactHit))
            return SanitizeFolderName(exactHit);

        // 3. Substring check against custom aliases and DJI codes
        foreach (var kv in _customAliases)
        {
            if (cleaned.Contains(kv.Key, StringComparison.OrdinalIgnoreCase))
                return SanitizeFolderName(kv.Value);
        }

        // 4. Smart brand-specific canonical rules
        string s = cleaned;

        // Sony: ILCE-XXXX -> αXXXX ; ILME-FX3 -> FX3
        var sonyIlce = Regex.Match(s, @"ILCE-([0-9A-Za-z]+)", RegexOptions.IgnoreCase);
        if (sonyIlce.Success)
        {
            string code = sonyIlce.Groups[1].Value.ToUpperInvariant();
            code = Regex.Replace(code, @"RM(\d+)A?$", "R$1");
            code = Regex.Replace(code, @"SM(\d+)$", "S$1");
            code = Regex.Replace(code, @"CM(\d+)$", "C$1");
            return SanitizeFolderName("α" + code);
        }

        var sonyIlme = Regex.Match(s, @"ILME-([0-9A-Za-z]+)", RegexOptions.IgnoreCase);
        if (sonyIlme.Success)
        {
            return SanitizeFolderName(sonyIlme.Groups[1].Value.ToUpperInvariant());
        }

        // DJI: strip "DJI " and "Osmo "
        if (s.Contains("Osmo", StringComparison.OrdinalIgnoreCase) || s.StartsWith("DJI", StringComparison.OrdinalIgnoreCase))
        {
            var dji = Regex.Replace(s, @"^(DJI\s*)+", "", RegexOptions.IgnoreCase);
            dji = Regex.Replace(dji, @"^Osmo\s*", "", RegexOptions.IgnoreCase);
            dji = Regex.Replace(dji, @"\s+", "");
            if (!string.IsNullOrWhiteSpace(dji))
            {
                if (ExactModelMap.TryGetValue(dji, out var mapped))
                    return SanitizeFolderName(mapped);
                return SanitizeFolderName(dji);
            }
        }

        // Canon: strip "Canon EOS " / "Canon ", compress "Mark IV/III/II" -> "4/3/2"
        if (s.StartsWith("Canon", StringComparison.OrdinalIgnoreCase) || s.StartsWith("EOS", StringComparison.OrdinalIgnoreCase))
        {
            var canon = Regex.Replace(s, @"^Canon\s*", "", RegexOptions.IgnoreCase);
            canon = Regex.Replace(canon, @"^EOS[\s-]*", "", RegexOptions.IgnoreCase);
            canon = Regex.Replace(canon, @"\s*Mark\s*IV\b", "4", RegexOptions.IgnoreCase);
            canon = Regex.Replace(canon, @"\s*Mark\s*III\b", "3", RegexOptions.IgnoreCase);
            canon = Regex.Replace(canon, @"\s*Mark\s*II\b", "2", RegexOptions.IgnoreCase);
            canon = Regex.Replace(canon, @"\s+", "");
            if (!string.IsNullOrWhiteSpace(canon))
                return SanitizeFolderName(canon);
        }

        // Nikon: strip "NIKON ", compress "Z6_3" / "Z 6III" -> "Z63", "Z 8" -> "Z8"
        if (s.StartsWith("NIKON", StringComparison.OrdinalIgnoreCase))
        {
            var nikon = Regex.Replace(s, @"^NIKON\s*", "", RegexOptions.IgnoreCase);
            nikon = Regex.Replace(nikon, @"_(\d+)$", "$1");
            nikon = Regex.Replace(nikon, @"\s*III\b", "3", RegexOptions.IgnoreCase);
            nikon = Regex.Replace(nikon, @"\s*II\b", "2", RegexOptions.IgnoreCase);
            nikon = Regex.Replace(nikon, @"\s+", "");
            if (!string.IsNullOrWhiteSpace(nikon))
                return SanitizeFolderName(nikon);
        }

        // Panasonic: strip "DC-" or "DMC-"
        if (s.StartsWith("DC-", StringComparison.OrdinalIgnoreCase) || s.StartsWith("DMC-", StringComparison.OrdinalIgnoreCase))
        {
            var lumix = Regex.Replace(s, @"^(?:DC|DMC)-", "", RegexOptions.IgnoreCase);
            return SanitizeFolderName(Regex.Replace(lumix, @"\s+", ""));
        }

        // Fujifilm / Leica / Insta360 / GoPro / Hasselblad generic brand prefix cleanup
        var generic = Regex.Replace(s, @"^(FUJIFILM|LEICA|HASSELBLAD|PANASONIC|SONY|OLYMPUS|OM\s*SYSTEM|PENTAX|RICOH|SIGMA|INSTA360|GOPRO)\s+", "", RegexOptions.IgnoreCase);
        generic = Regex.Replace(generic, @"\s*Mark\s*IV\b", "4", RegexOptions.IgnoreCase);
        generic = Regex.Replace(generic, @"\s*Mark\s*III\b", "3", RegexOptions.IgnoreCase);
        generic = Regex.Replace(generic, @"\s*Mark\s*II\b", "2", RegexOptions.IgnoreCase);
        generic = Regex.Replace(generic, @"\s+Black$", "", RegexOptions.IgnoreCase);
        generic = Regex.Replace(generic, @"[\s-]+", "");

        return string.IsNullOrWhiteSpace(generic) ? "未知机型" : SanitizeFolderName(generic);
    }

    private static string? TryReadSonySidecarXmlModel(string videoPath)
    {
        try
        {
            string? dir = Path.GetDirectoryName(videoPath);
            string stem = Path.GetFileNameWithoutExtension(videoPath);
            if (string.IsNullOrEmpty(dir)) return null;

            string[] candidates =
            {
                Path.Combine(dir, $"{stem}M01.XML"),
                Path.Combine(dir, $"{stem}.XML")
            };

            foreach (var xmlPath in candidates)
            {
                if (!File.Exists(xmlPath)) continue;
                var doc = XDocument.Load(xmlPath);
                var deviceElem = doc.Descendants().FirstOrDefault(e => e.Name.LocalName.Equals("Device", StringComparison.OrdinalIgnoreCase));
                var modelAttr = deviceElem?.Attribute("modelName")?.Value;
                if (!string.IsNullOrWhiteSpace(modelAttr))
                    return modelAttr.Trim();
            }
        }
        catch
        {
            // Ignore malformed sidecars
        }
        return null;
    }

    private static string? TryScanBinaryForModelToken(string filePath)
    {
        try
        {
            using var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            const int chunkSize = 262144; // 256 KB head + 256 KB tail (MP4 moov/udta atom is often at end of file)
            long len = fs.Length;

            byte[] head = new byte[(int)Math.Min(chunkSize, len)];
            int readHead = fs.Read(head, 0, head.Length);
            var hit = MatchBinaryChunk(head, readHead);
            if (hit != null) return hit;

            if (len > chunkSize)
            {
                long tailStart = Math.Max(0, len - chunkSize);
                fs.Seek(tailStart, SeekOrigin.Begin);
                byte[] tail = new byte[(int)(len - tailStart)];
                int readTail = fs.Read(tail, 0, tail.Length);
                return MatchBinaryChunk(tail, readTail);
            }
        }
        catch
        {
            // Ignore read errors
        }
        return null;
    }

    private static string? MatchBinaryChunk(byte[] buffer, int count)
    {
        // Decode as ASCII-safe string replacing non-printable bytes with spaces so regex finds embedded tokens cleanly
        var sb = new StringBuilder(count);
        for (int i = 0; i < count; i++)
        {
            byte b = buffer[i];
            sb.Append(b is >= 32 and <= 126 ? (char)b : ' ');
        }
        string text = sb.ToString();

        foreach (var (pattern, extractor) in BinaryVideoPatterns)
        {
            var m = pattern.Match(text);
            if (m.Success)
            {
                var candidate = extractor(m).Trim();
                if (!string.IsNullOrWhiteSpace(candidate))
                    return candidate;
            }
        }

        return null;
    }

    private static bool IsGenericSoftwareString(string value)
    {
        string lower = value.ToLowerInvariant();
        return lower.StartsWith("lavf") || lower.StartsWith("ffmpeg") || lower.StartsWith("adobe") || lower == "mp4";
    }

    public static string SanitizeFolderName(string name)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var sb = new StringBuilder(name.Length);
        foreach (char c in name.Trim())
        {
            if (Array.IndexOf(invalid, c) < 0)
                sb.Append(c);
        }
        string result = sb.ToString().Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(result) ? "未知机型" : result;
    }
}
