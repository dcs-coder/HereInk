using System;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace HereInk
{
    // Only test shortcuts in a private, temporary directory. No startup
    // folder access, process launches or writes to the user's preferences.
    internal static class LaunchSettingsTest
    {
        private static int checks;
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception("FAIL " + message);
            checks++;
        }

        // Independent fixture for legacy and third-party shortcuts.
        private static void Fixture(string path, string target, string args)
        {
            object shell = null, link = null;
            try
            {
                shell = Activator.CreateInstance(Type.GetTypeFromProgID("WScript.Shell", true));
                link = shell.GetType().InvokeMember("CreateShortcut", BindingFlags.InvokeMethod,
                    null, shell, new object[] { path });
                link.GetType().InvokeMember("TargetPath", BindingFlags.SetProperty, null, link, new object[] { target });
                link.GetType().InvokeMember("Arguments", BindingFlags.SetProperty, null, link, new object[] { args });
                link.GetType().InvokeMember("Save", BindingFlags.InvokeMethod, null, link, null);
            }
            finally
            {
                if (link != null) Marshal.ReleaseComObject(link);
                if (shell != null) Marshal.ReleaseComObject(shell);
            }
        }

        private static string Bytes(string file) { return Convert.ToBase64String(File.ReadAllBytes(file)); }

        private static void Conflict(string path, string owner)
        {
            string before = Bytes(path);
            Check(LaunchShortcut.Read(path, owner) == 0, "foreign entry never counts as enabled");
            LaunchShortcut.Write(path, owner, 0);
            Check(Bytes(path) == before, "manual mode leaves foreign entry intact");
            foreach (int mode in new[] { 1, 2 })
            {
                bool failed = false;
                try { LaunchShortcut.Write(path, owner, mode); }
                catch (IOException) { failed = true; }
                Check(failed && Bytes(path) == before, "foreign entry cannot be replaced");
            }
        }

        [STAThread]
        public static int Main()
        {
            string folder = Path.Combine(Path.GetTempPath(), "HereInk-Launch-" + Guid.NewGuid().ToString("N"));
            string path = Path.Combine(folder, "圈这里 - 启动.lnk");
            string sibling = Path.Combine(folder, "other.lnk");
            string target = Path.Combine(folder, "圈这里 测试.exe");
            string other = Path.Combine(folder, "other.exe");
            Directory.CreateDirectory(folder);
            try
            {
                File.WriteAllText(target, "fixture");
                File.WriteAllText(other, "fixture");
                Fixture(sibling, other, "--quiet");
                string existing = Bytes(sibling);
                Check(LaunchShortcut.Read(path, target) == 0, "missing entry");
                LaunchShortcut.Write(path, target, 0);
                Check(!File.Exists(path), "manual default has no shortcut");
                LaunchShortcut.Write(path, target, 2);
                Check(LaunchShortcut.Read(path, target) == 2, "create wait shortcut");
                LaunchShortcut.Write(path, target, 1);
                Check(LaunchShortcut.Read(path, target) == 1, "change to tray");
                string old = Bytes(path);
                LaunchShortcut.Write(path, target, 1);
                Check(Bytes(path) == old, "unchanged setting is not rewritten");
                foreach (int invalid in new[] { -1, 3 })
                {
                    bool rejected = false;
                    try { LaunchShortcut.Write(path, target, invalid); }
                    catch (ArgumentOutOfRangeException) { rejected = true; }
                    Check(rejected && Bytes(path) == old, "invalid mode leaves original unchanged");
                }

                using (var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    bool blocked = false;
                    try { LaunchShortcut.Write(path, target, 2); }
                    catch (IOException) { blocked = true; }
                    catch (UnauthorizedAccessException) { blocked = true; }
                    Check(blocked && Bytes(path) == old, "failed replacement preserves the old link");
                }
                Check(Directory.GetFiles(folder, "*.tmp").Length == 0, "failed replacement leaves no pending file");
                LaunchShortcut.Write(path, target, 0);
                Check(!File.Exists(path), "disable owned tray shortcut");
                Fixture(path, target, "--quiet");
                Check(LaunchShortcut.Read(path, target) == 1, "recognize 2.4 login shortcut");
                LaunchShortcut.Write(path, target, 2);
                Check(LaunchShortcut.Read(path, target) == 2, "upgrade existing shortcut");
                LaunchShortcut.Write(path, target, 0);
                Check(!File.Exists(path), "disable owned wait shortcut");
                Fixture(path, target, "--wait-skydive");
                Check(LaunchShortcut.Read(path, target) == 2, "recognize exact wait argument");
                Fixture(path, other, "--wait-skydive");
                Conflict(path, target);
                Fixture(path, target, "--quiet --other");
                Conflict(path, target);
                Check(Bytes(sibling) == existing, "neighboring shortcut is untouched");
                Console.WriteLine("PASS {0} launch shortcut checks.", checks);
                return 0;
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
            finally
            {
                foreach (string file in new[] { path, sibling, target, other }) File.Delete(file);
                Directory.Delete(folder);
            }
        }
    }
}
