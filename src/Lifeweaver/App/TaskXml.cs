using System.Xml.Linq;

namespace Lifeweaver.App;

/// <summary>Builds the Task Scheduler 1.2 definition of the "Lifeweaver" autostart task.</summary>
public static class TaskXml
{
    static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";
    const string PrincipalId = "Author";

    /// <summary>
    /// At logon of <paramref name="userId"/> (DOMAIN\user), run <paramref name="exePath"/> without arguments,
    /// interactively, with highest privileges, no time limit, also on battery, restarted on failure.
    /// Elements follow the order Task Scheduler itself exports. The text carries a UTF-16 declaration, so it
    /// must be written to disk as UTF-16 for <c>schtasks /XML</c>.
    /// </summary>
    public static string Build(string exePath, string userId)
    {
        var task = new XElement(Ns + "Task", new XAttribute("version", "1.2"),
            new XElement(Ns + "RegistrationInfo",
                new XElement(Ns + "Description", "Lifeweaver: screenshots on Shift+Win+S")),
            new XElement(Ns + "Triggers",
                new XElement(Ns + "LogonTrigger",
                    new XElement(Ns + "Enabled", "true"),
                    new XElement(Ns + "UserId", userId))),
            new XElement(Ns + "Principals",
                new XElement(Ns + "Principal", new XAttribute("id", PrincipalId),
                    new XElement(Ns + "UserId", userId),
                    new XElement(Ns + "LogonType", "InteractiveToken"),
                    new XElement(Ns + "RunLevel", "HighestAvailable"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "AllowHardTerminate", "true"),
                new XElement(Ns + "StartWhenAvailable", "true"),
                new XElement(Ns + "RunOnlyIfNetworkAvailable", "false"),
                new XElement(Ns + "AllowStartOnDemand", "true"),
                new XElement(Ns + "Enabled", "true"),
                new XElement(Ns + "Hidden", "false"),
                new XElement(Ns + "RunOnlyIfIdle", "false"),
                new XElement(Ns + "WakeToRun", "false"),
                new XElement(Ns + "ExecutionTimeLimit", "PT0S"),
                new XElement(Ns + "Priority", "4"),
                new XElement(Ns + "RestartOnFailure",
                    new XElement(Ns + "Interval", "PT1M"),
                    new XElement(Ns + "Count", "3"))),
            new XElement(Ns + "Actions", new XAttribute("Context", PrincipalId),
                new XElement(Ns + "Exec",
                    new XElement(Ns + "Command", exePath))));

        return "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" + task.ToString();
    }
}
