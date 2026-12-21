using System;
using System.IO;
using System.Runtime.CompilerServices;
using vShell.Core;
using Xunit;

// vShell keeps its state in statics (the notification history, the backups' flags): one test at a time
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace vShell.Tests
{
    /// <summary>
    /// Every test runs in a folder of its own under %TEMP% - set before anything of vShell's is touched, so nothing here can read or
    /// write your real %APPDATA%\vShell (or vTerm's settings).
    /// </summary>
    public static class TestData
    {
        public static string Root { get; private set; }
        public static string VShell { get { return Path.Combine(Root, "vShell"); } }
        public static string VTerm { get { return Path.Combine(Root, "vTerm"); } }

        [ModuleInitializer]
        internal static void Init()
        {
            Root = Path.Combine(Path.GetTempPath(), "vShell.Tests-" + Guid.NewGuid().ToString("N").Substring(0, 8));
            Directory.CreateDirectory(VShell);
            Directory.CreateDirectory(VTerm);
            Environment.SetEnvironmentVariable("VSHELL_DATA_DIR", VShell);
            Environment.SetEnvironmentVariable("VTERM_DATA_DIR", VTerm);
            vSuite.App.Init("vShell", "VSHELL", "https://example.invalid");
            AppDomain.CurrentDomain.ProcessExit += delegate { try { vSuite.Log.Flush(); Directory.Delete(Root, true); } catch { } };
        }

        /// <summary>Empty folders and nothing remembered: call first in every test that reads or writes files.</summary>
        public static void Fresh()
        {
            Assert.StartsWith(Path.GetTempPath(), BarSettings.ConfigDir, StringComparison.OrdinalIgnoreCase);      // never the real one
            Notify.ResetForTests();
            SettingsBackup.RestoredFrom = null; SettingsBackup.BrokenCopy = null;
            SettingsBackup.SaveBlocked = false; SettingsBackup.Unreadable = false;
            TimeText.Use24 = false;
            foreach (string dir in new[] { VShell, VTerm })
            {
                foreach (string f in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
                    if (!f.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) File.Delete(f);
            }
        }

        public static string SettingsFile { get { return BarSettings.ConfigPath; } }
        public static void WriteSettings(string json) { Directory.CreateDirectory(VShell); File.WriteAllText(SettingsFile, json); }
    }
}
