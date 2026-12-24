using System.Xml.Linq;
using CpuSpikeWatcher.Core.Windows;

namespace CpuSpikeWatcher.Core.Tests.Windows;

[TestClass]
public sealed class StartupTaskTests
{
    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    private static XDocument Build(string exe = @"C:\Tools\CpuSpikeWatcher.exe", string user = @"LAPTOP\Squid") =>
        XDocument.Parse(StartupTask.BuildXml(exe, user).Replace("encoding=\"UTF-16\"", ""));

    [TestMethod]
    public void UserAndExe_TaskBuilt_StartsThatExeMinimizedAtThatUsersSignIn()
    {
        var doc = Build();
        Assert.AreEqual(@"C:\Tools\CpuSpikeWatcher.exe", doc.Descendants(Ns + "Command").Single().Value);
        Assert.AreEqual("--minimized", doc.Descendants(Ns + "Arguments").Single().Value);
        Assert.AreEqual(@"LAPTOP\Squid", doc.Descendants(Ns + "LogonTrigger").Single().Element(Ns + "UserId")!.Value);
    }

    [TestMethod]
    public void TaskBuilt_Settings_RunsElevatedOnBatteryWithNoTimeLimit()
    {
        var doc = Build();
        Assert.AreEqual("HighestAvailable", doc.Descendants(Ns + "RunLevel").Single().Value);
        Assert.AreEqual("false", doc.Descendants(Ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.AreEqual("false", doc.Descendants(Ns + "StopIfGoingOnBatteries").Single().Value);
        Assert.AreEqual("PT0S", doc.Descendants(Ns + "ExecutionTimeLimit").Single().Value);
    }

    [TestMethod]
    public void PathWithXmlCharacters_TaskBuilt_StaysValidXml()
    {
        var doc = Build(@"C:\R&D <tools>\w.exe", "A&B");
        Assert.AreEqual(@"C:\R&D <tools>\w.exe", doc.Descendants(Ns + "Command").Single().Value);
    }
}
