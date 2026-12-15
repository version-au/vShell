using System;
using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace vShell.Core
{
    /// <summary>
    /// The program set to open on Win+E instead of File Explorer: the per-user command of the "Explorer" item's "opennewwindow" verb,
    /// which vXplorer's "Open folders with vXplorer" writes (as other file managers do). Windows 11 stopped using it for the key itself
    /// (the December 2026 update opens File Explorer straight away), so while it's set vShell takes Win+E and starts it (WinKeyHook).
    /// </summary>
    public static class WinECommand
    {
        const string Key = @"Software\Classes\CLSID\{52205fd8-5dfb-447d-801a-d0b52f2e83e1}\shell\opennewwindow\command";

        /// <summary>The program and its arguments, or null when Win+E is File Explorer's (nothing set, or the program is gone).</summary>
        public static Tuple<string, string> Read()
        {
            try
            {
                string cmd;
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Key))
                    cmd = k == null ? null : k.GetValue("") as string;
                return Parse(cmd);
            }
            catch { return null; }
        }

        /// <summary>"C:\x\app.exe" args, or C:\x\app.exe args. File Explorer itself (or a program that isn't there) = null.</summary>
        public static Tuple<string, string> Parse(string cmd)
        {
            cmd = (cmd ?? "").Trim();
            if (cmd.Length == 0) return null;
            string exe, args;
            if (cmd[0] == '"')
            {
                int end = cmd.IndexOf('"', 1);
                if (end < 0) return null;
                exe = cmd.Substring(1, end - 1);
                args = cmd.Substring(end + 1).Trim();
            }
            else if (File.Exists(cmd)) { exe = cmd; args = ""; }
            else
            {
                int sp = cmd.IndexOf(' ');
                exe = sp < 0 ? cmd : cmd.Substring(0, sp);
                args = sp < 0 ? "" : cmd.Substring(sp + 1).Trim();
            }
            exe = Environment.ExpandEnvironmentVariables(exe);
            if (string.Equals(Path.GetFileName(exe), "explorer.exe", StringComparison.OrdinalIgnoreCase)) return null;
            return File.Exists(exe) ? Tuple.Create(exe, args) : null;
        }

        public static void Open(Tuple<string, string> cmd)
        {
            if (cmd == null) return;
            try
            {
                var psi = new ProcessStartInfo(cmd.Item1, cmd.Item2) { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(cmd.Item1) };
                Process.Start(psi);
            }
            catch (Exception ex) { Log.Write("Win+E: couldn't start " + cmd.Item1 + ": " + ex.Message); }
        }
    }
}
