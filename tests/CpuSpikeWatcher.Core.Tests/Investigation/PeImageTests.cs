using CpuSpikeWatcher.Core.Investigation;

namespace CpuSpikeWatcher.Core.Tests.Investigation;

[TestClass]
public sealed class PeImageTests
{
    private static byte[] FakePe(int peOffset, uint sizeOfImage, bool pe64 = true)
    {
        var bytes = new byte[peOffset + 24 + 240];
        bytes[0] = (byte)'M';
        bytes[1] = (byte)'Z';
        BitConverter.GetBytes(peOffset).CopyTo(bytes, 0x3C);
        bytes[peOffset] = (byte)'P';
        bytes[peOffset + 1] = (byte)'E';
        BitConverter.GetBytes((ushort)(pe64 ? 0x20B : 0x10B)).CopyTo(bytes, peOffset + 24);
        BitConverter.GetBytes(sizeOfImage).CopyTo(bytes, peOffset + 24 + 56);
        return bytes;
    }

    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public void ValidPeFile_Read_ReturnsSizeOfImage(bool pe64)
    {
        using var stream = new MemoryStream(FakePe(0x80, 0x5A000, pe64));
        Assert.AreEqual(0x5A000u, PeImage.ReadSizeOfImage(stream));
    }

    [TestMethod]
    public void FileWithoutMzHeader_Read_ReturnsNull()
    {
        var bytes = FakePe(0x80, 0x1000);
        bytes[0] = (byte)'X';
        using var stream = new MemoryStream(bytes);
        Assert.IsNull(PeImage.ReadSizeOfImage(stream));
    }

    [TestMethod]
    public void FileWithoutPeSignature_Read_ReturnsNull()
    {
        var bytes = FakePe(0x80, 0x1000);
        bytes[0x81] = (byte)'Z';
        using var stream = new MemoryStream(bytes);
        Assert.IsNull(PeImage.ReadSizeOfImage(stream));
    }

    [TestMethod]
    public void TruncatedFile_Read_ReturnsNull()
    {
        using var stream = new MemoryStream(FakePe(0x80, 0x1000)[..0x90]);
        Assert.IsNull(PeImage.ReadSizeOfImage(stream));
    }

    [TestMethod]
    public void PeOffsetPastEndOfFile_Read_ReturnsNull()
    {
        var bytes = FakePe(0x80, 0x1000);
        BitConverter.GetBytes(0x10000).CopyTo(bytes, 0x3C);
        using var stream = new MemoryStream(bytes);
        Assert.IsNull(PeImage.ReadSizeOfImage(stream));
    }

    [TestMethod]
    [DataRow(@"\SystemRoot\System32\drivers\ACPI.sys", @"C:\Windows\System32\drivers\ACPI.sys")]
    [DataRow(@"\??\C:\Program Files\Vendor\x.sys", @"C:\Program Files\Vendor\x.sys")]
    [DataRow(@"\Windows\System32\ntoskrnl.exe", @"C:\Windows\System32\ntoskrnl.exe")]
    [DataRow(@"System32\drivers\Netwtw14.sys", @"C:\Windows\System32\drivers\Netwtw14.sys")]
    [DataRow(@"ndis.sys", @"C:\Windows\System32\drivers\ndis.sys")]
    [DataRow(@"D:\Drivers\odd.sys", @"D:\Drivers\odd.sys")]
    public void KernelStylePath_Normalized_BecomesFullPath(string input, string expected)
    {
        Assert.AreEqual(expected, PeImage.NormalizeDriverPath(input, @"C:\Windows\"));
    }

    [TestMethod]
    [DataRow(@"C:\Windows\System32\drivers\ACPI.sys", "ACPI.sys")]
    [DataRow("/tmp/x.sys", "x.sys")]
    [DataRow("plain.sys", "plain.sys")]
    public void AnyPath_FileNameTaken_ReturnsLastPart(string path, string expected)
    {
        Assert.AreEqual(expected, PeImage.FileName(path));
    }
}
