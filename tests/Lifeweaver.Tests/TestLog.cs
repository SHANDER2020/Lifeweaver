using System.Runtime.CompilerServices;
using Lifeweaver.Core;

namespace Lifeweaver.Tests;

static class TestLog
{
    /// <summary>Tests never write to the user's real %APPDATA%\Lifeweaver\log.txt.</summary>
    [ModuleInitializer]
    internal static void Redirect() =>
        Log.DefaultPath = Path.Combine(Path.GetTempPath(), "Lifeweaver.Tests", $"log-{Environment.ProcessId}.txt");
}
