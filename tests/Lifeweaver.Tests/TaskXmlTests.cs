using System.Xml.Linq;
using Lifeweaver.App;

namespace Lifeweaver.Tests;

public class TaskXmlTests
{
    static XDocument Build() => XDocument.Parse(TaskXml.Build(@"C:\a & b\Lifeweaver.exe", @"PC\user"));

    [Fact]
    public void TaskXml_HasHighestPrivilegesAndNoTimeLimit()
    {
        var x = Build();
        var ns = x.Root!.Name.Namespace;
        Assert.Equal("HighestAvailable", x.Descendants(ns + "RunLevel").Single().Value);
        Assert.Equal("PT0S", x.Descendants(ns + "ExecutionTimeLimit").Single().Value);
        Assert.Equal("false", x.Descendants(ns + "DisallowStartIfOnBatteries").Single().Value);
        Assert.Equal("false", x.Descendants(ns + "StopIfGoingOnBatteries").Single().Value);
        Assert.Equal("4", x.Descendants(ns + "Priority").Single().Value);
        Assert.Equal(@"PC\user", x.Descendants(ns + "LogonTrigger").Single().Element(ns + "UserId")!.Value);
        Assert.Equal(["Enabled", "UserId"], x.Descendants(ns + "LogonTrigger").Single().Elements().Select(e => e.Name.LocalName).ToArray());
        Assert.Equal(@"C:\a & b\Lifeweaver.exe", x.Descendants(ns + "Command").Single().Value);
    }

    [Fact]
    public void TaskXml_IsVersion12WithUtf16Declaration()
    {
        string xml = TaskXml.Build(@"C:\x\Lifeweaver.exe", @"PC\user");
        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"UTF-16\"?>", xml);
        var root = XDocument.Parse(xml).Root!;
        Assert.Equal("Task", root.Name.LocalName);
        Assert.Equal("http://schemas.microsoft.com/windows/2004/02/mit/task", root.Name.NamespaceName);
        Assert.Equal("1.2", root.Attribute("version")!.Value);
    }

    [Fact]
    public void TaskXml_EscapesAmpersandInCommand() =>
        Assert.Contains(@"<Command>C:\a &amp; b\Lifeweaver.exe</Command>", TaskXml.Build(@"C:\a & b\Lifeweaver.exe", @"PC\user"));

    [Fact]
    public void TaskXml_PrincipalIsInteractiveTokenForUser()
    {
        var x = Build();
        var ns = x.Root!.Name.Namespace;
        var principal = x.Descendants(ns + "Principal").Single();
        Assert.Equal(@"PC\user", principal.Element(ns + "UserId")!.Value);
        Assert.Equal("InteractiveToken", principal.Element(ns + "LogonType")!.Value);
        Assert.Equal(principal.Attribute("id")!.Value, x.Descendants(ns + "Actions").Single().Attribute("Context")!.Value);
    }

    [Fact]
    public void TaskXml_SettingsMatchSpec()
    {
        var x = Build();
        var ns = x.Root!.Name.Namespace;
        var s = x.Root!.Element(ns + "Settings")!;
        Assert.Equal("IgnoreNew", s.Element(ns + "MultipleInstancesPolicy")!.Value);
        Assert.Equal("true", s.Element(ns + "AllowHardTerminate")!.Value);
        Assert.Equal("true", s.Element(ns + "StartWhenAvailable")!.Value);
        Assert.Equal("PT1M", s.Element(ns + "RestartOnFailure")!.Element(ns + "Interval")!.Value);
        Assert.Equal("3", s.Element(ns + "RestartOnFailure")!.Element(ns + "Count")!.Value);
    }

    [Fact]
    public void TaskXml_ExecHasNoArguments()
    {
        var x = Build();
        var ns = x.Root!.Name.Namespace;
        var exec = x.Descendants(ns + "Exec").Single();
        Assert.Null(exec.Element(ns + "Arguments"));
    }

    [Fact]
    public void TaskXml_TopLevelElementsInTaskSchedulerOrder()
    {
        var names = Build().Root!.Elements().Select(e => e.Name.LocalName).ToArray();
        Assert.Equal(["RegistrationInfo", "Triggers", "Principals", "Settings", "Actions"], names);
    }
}
