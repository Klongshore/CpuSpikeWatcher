using CpuSpikeWatcher.Core.Knowledge;

namespace CpuSpikeWatcher.Core.Tests.Knowledge;

[TestClass]
public sealed class KnownCulpritsTests
{
    private const string Defender = "Microsoft Defender Antivirus scanning. Often a scheduled or post-update scan, or scanning files another program is writing.";

    [TestMethod]
    [DataRow("MsMpEng")]
    [DataRow("MsMpEng.exe")]
    [DataRow("msmpeng.EXE")]
    [DataRow("MSMPENG")]
    public void KnownProcessName_LookedUp_ReturnsNoteWhateverTheCase(string name)
    {
        Assert.AreEqual(Defender, KnownCulprits.ForProcess(name));
    }

    [TestMethod]
    public void UnknownProcessName_LookedUp_ReturnsNull()
    {
        Assert.IsNull(KnownCulprits.ForProcess("notepad.exe"));
    }

    [TestMethod]
    [DataRow("wuauserv")]
    [DataRow("WUAUSERV")]
    public void KnownService_LookedUp_ReturnsNote(string name)
    {
        Assert.AreEqual("Windows Update.", KnownCulprits.ForService(name));
    }

    [TestMethod]
    public void UnknownService_LookedUp_ReturnsNull()
    {
        Assert.IsNull(KnownCulprits.ForService("MyVendorUpdater"));
    }

    [TestMethod]
    [DataRow("Netwtw14.sys")]
    [DataRow("netwtw08.sys")]
    public void VersionedIntelWifiDriver_LookedUp_MatchedByPrefix(string name)
    {
        StringAssert.StartsWith(KnownCulprits.ForDriver(name), "Intel Wi-Fi driver.");
    }

    [TestMethod]
    [DataRow("ACPI.sys")]
    [DataRow("acpi.sys")]
    public void AcpiDriver_LookedUp_ReturnsAcpiNote(string name)
    {
        StringAssert.StartsWith(KnownCulprits.ForDriver(name), "ACPI: firmware power management");
    }

    [TestMethod]
    public void ShortPrefixFollowedByDot_LookedUp_Matches()
    {
        Assert.AreEqual("Kernel streaming: audio or webcam streams.", KnownCulprits.ForDriver("ks.sys"));
    }

    [TestMethod]
    public void ShortPrefixFollowedByMoreLetters_LookedUp_DoesNotMatch()
    {
        Assert.IsNull(KnownCulprits.ForDriver("kscaptur.sys"));
    }

    [TestMethod]
    public void ShortPrefixAlone_LookedUp_Matches()
    {
        Assert.AreEqual("Hardware abstraction layer (timers, interrupt controller).", KnownCulprits.ForDriver("hal"));
    }

    [TestMethod]
    [DataRow("mydevice.sys")]
    [DataRow("")]
    [DataRow("(unknown driver)")]
    public void UnknownDriver_LookedUp_ReturnsNull(string name)
    {
        Assert.IsNull(KnownCulprits.ForDriver(name));
    }
}
