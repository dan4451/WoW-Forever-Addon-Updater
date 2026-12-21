using System;
using System.IO;
using System.Threading;

[assembly: System.Reflection.AssemblyVersion("42.0.0.0")]

static class UpdateTarget
{
    static void Main()
    {
        var id = Environment.GetEnvironmentVariable("FOREVER_UPDATER_RESTART");
        if (String.IsNullOrEmpty(id)) return;
        using (var signal = EventWaitHandle.OpenExisting(@"Local\ForeverUpdater-" + id))
        {
            File.WriteAllText("restarted.txt", Environment.GetEnvironmentVariable("FOREVER_UPDATER_FOLDER"));
            signal.Set();
        }
    }
}
